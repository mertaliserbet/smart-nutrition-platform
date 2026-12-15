import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_controller.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_page.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_selection_editor.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_entry.dart';
import 'package:smart_nutrition_mobile/features/nutrition/manual_meal_log_page.dart';
import 'food_analysis_test_support.dart';
import 'meal_log_test_support.dart';

class NativePickerFixture extends ImagePicker {
  XFile? value;
  PlatformException? error;
  ImageSource? selected;
  bool? metadata;
  @override
  Future<XFile?> pickImage({
    required ImageSource source,
    double? maxWidth,
    double? maxHeight,
    int? imageQuality,
    CameraDevice preferredCameraDevice = CameraDevice.rear,
    bool requestFullMetadata = true,
  }) async {
    selected = source;
    metadata = requestFullMetadata;
    expect(maxWidth, 1600);
    expect(maxHeight, 1600);
    expect(imageQuality, 85);
    if (error != null) throw error!;
    return value;
  }
}

void main() {
  testWidgets(
    'native picker handles permission, cancel, bytes and requested source',
    (tester) async {
      final native = NativePickerFixture();
      final picker = FoodImagePicker(picker: native);
      expect(await picker.pick(FoodImageSource.gallery), isNull);
      expect(native.selected, ImageSource.gallery);
      native.error = PlatformException(code: 'camera_access_denied');
      await expectLater(
        picker.pick(FoodImageSource.camera),
        throwsA(
          isA<FoodImageException>().having(
            (e) => e.message,
            'permission',
            contains('Kamera izni'),
          ),
        ),
      );
      native.error = null;
      final image = await foodTestImage();
      native.value = XFile.fromData(image.bytes, name: 'synthetic.png');
      final picked = await tester.runAsync(
        () => picker.pick(FoodImageSource.camera),
      );
      expect(picked!.mimeType, 'image/png');
      expect(native.metadata, isFalse);
    },
  );
  testWidgets('bad formats, oversize and corrupt bytes are rejected', (
    tester,
  ) async {
    for (final bytes in [
      Uint8List.fromList([71, 73, 70, 56]),
      Uint8List(4 * 1024 * 1024 + 1),
      Uint8List.fromList([255, 216, 255, 0]),
    ]) {
      await expectLater(
        FoodImagePicker.validate(bytes),
        throwsA(isA<FoodImageException>()),
      );
    }
  });
  testWidgets('manual and photo paths remain separately accessible', (
    tester,
  ) async {
    final session = MealTestSession();
    addTearDown(session.dispose);
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          home: Builder(
            builder: (context) => Scaffold(
              body: TextButton(
                onPressed: () =>
                    openMealEntry(context, api: FoodMealTestApi(session)),
                child: const Text('Ekle'),
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('Ekle'));
    await tester.pumpAndSettle();
    expect(find.text('Fotoğrafla analiz et'), findsOneWidget);
    await tester.tap(find.text('Manuel öğün ekle'));
    await tester.pumpAndSettle();
    expect(find.byType(ManualMealLogPage), findsOneWidget);
  });
  for (final dark in [false, true]) {
    testWidgets(
      'photo selection previews without upload, dark=$dark, narrow large text',
      (tester) async {
        tester.view.physicalSize = const Size(340, 850);
        tester.view.devicePixelRatio = 1;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);
        final session = MealTestSession();
        final api = FoodTestApi(session);
        final meals = FoodMealTestApi(session);
        final picker = FoodTestPicker()..next = await foodTestImage();
        addTearDown(session.dispose);
        await tester.pumpWidget(
          MaterialApp(
            theme: dark ? ThemeData.dark() : ThemeData.light(),
            builder: (context, child) => MediaQuery(
              data: MediaQuery.of(
                context,
              ).copyWith(textScaler: const TextScaler.linear(1.5)),
              child: child!,
            ),
            home: FoodAnalysisPage(api: api, mealApi: meals, picker: picker),
          ),
        );
        await tester.pumpAndSettle();
        await tester.tap(find.text('Galeriden seç'));
        await tester.pumpAndSettle();
        expect(picker.sources, [FoodImageSource.gallery]);
        expect(api.uploads, 0);
        expect(find.byType(Image), findsOneWidget);
        expect(tester.takeException(), isNull);
        picker.next = null;
        await tester.tap(find.text('Fotoğrafı değiştir'));
        await tester.pumpAndSettle();
        expect(find.byType(Image), findsOneWidget);
        await tester.pumpWidget(const SizedBox());
        await tester.pump();
      },
    );
  }
  testWidgets(
    'completed result shows uncertainties, unknowns and requires explicit consent',
    (tester) async {
      final session = MealTestSession();
      final api = FoodTestApi(session);
      final meals = FoodMealTestApi(session);
      final c = FoodAnalysisController(api, meals)
        ..setImage(await foodTestImage());
      await c.upload();
      addTearDown(session.dispose);
      await tester.pumpWidget(
        MaterialApp(
          home: FoodAnalysisPage(controller: c, picker: FoodTestPicker()),
        ),
      );
      await tester.pumpAndSettle();
      await tester.scrollUntilVisible(
        find.text('Birden fazla olası eşleşme; seçim yapın'),
        250,
        scrollable: find.byType(Scrollable).first,
      );
      expect(
        find.text('Birden fazla olası eşleşme; seçim yapın'),
        findsOneWidget,
      );
      expect(meals.creates, 0);
      await tester.scrollUntilVisible(
        find.text('Besin değerlerini hesapla'),
        300,
        scrollable: find.byType(Scrollable).first,
      );
      await tester.tap(find.text('Besin değerlerini hesapla'));
      await tester.pumpAndSettle();
      expect(find.textContaining('Kısmi toplam:'), findsOneWidget);
      expect(find.textContaining('Kalori: Bilinmiyor'), findsOneWidget);
      await tester.scrollUntilVisible(find.text('Onayla ve öğünü kaydet'), 300, scrollable: find.byType(Scrollable).first);
      final button = tester.widget<FilledButton>(
        find.widgetWithText(FilledButton, 'Onayla ve öğünü kaydet'),
      );
      expect(button.onPressed, isNull);
      await tester.tap(find.byType(CheckboxListTile));
      await tester.pumpAndSettle();
      expect(
        tester
            .widget<FilledButton>(
              find.widgetWithText(FilledButton, 'Onayla ve öğünü kaydet'),
            )
            .onPressed,
        isNotNull,
      );
      c.remove(0);
      await tester.pumpAndSettle();
      expect(find.text('Onayla ve öğünü kaydet'), findsNothing);
      await tester.pumpWidget(const SizedBox());
    },
  );
  testWidgets('candidate selection and verified portion amount editor', (
    tester,
  ) async {
    final session = MealTestSession();
    addTearDown(session.dispose);
    final api = FoodTestApi(session);
    FoodSelection? selected;
    await tester.pumpWidget(
      MaterialApp(
        home: Builder(
          builder: (context) => Scaffold(
            body: TextButton(
              onPressed: () async {
                selected = await editFoodSelection(
                  context,
                  api,
                  FoodSelection(name: 'Muz'),
                  candidates: [FoodItem(foodJson())],
                );
              },
              child: const Text('Düzenle'),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('Düzenle'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Katalogdan seç / değiştir'));
    await tester.pumpAndSettle();
    expect(find.byType(FoodCatalogPicker), findsOneWidget);
    expect(api.searches, 0);
    expect(
      find.textContaining('Pişmeden önce · Besin veritabanı'),
      findsOneWidget,
    );
    expect(find.textContaining('USDA'), findsNothing);
    await tester.tap(find.text('Muz, olgun'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Miktar bilinmiyor'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Kaynaklı katalog porsiyonu').last);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Katalog porsiyonu'));
    await tester.pumpAndSettle();
    await tester.tap(find.textContaining('1 muz ·').last);
    await tester.pumpAndSettle();
    await tester.enterText(
      find.widgetWithText(TextFormField, 'Porsiyon miktarı'),
      '0,5',
    );
    await tester.ensureVisible(find.text('Seçimi uygula'));
    await tester.tap(find.text('Seçimi uygula'));
    await tester.pumpAndSettle();
    expect(selected!.food!.id, foodId);
    expect(selected!.grams, isNull);
    expect(selected!.portionAmount, 0.5);
    expect(selected!.valid, isTrue);
  });
}
