import 'dart:async';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_controller.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_page.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_search.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_entry.dart';
import 'package:smart_nutrition_mobile/features/nutrition/manual_meal_log_page.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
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
    expect(find.text('Fotoğrafla ekle'), findsOneWidget);
    await tester.tap(find.text('Kendin yaz'));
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
        expect(find.textContaining('Google Gemini'), findsOneWidget);
        await tester.ensureVisible(find.text('Galeriden seç'));
        await tester.tap(find.text('Galeriden seç'));
        await tester.pumpAndSettle();
        expect(picker.sources, [FoodImageSource.gallery]);
        expect(api.uploads, 0);
        expect(photo, findsOneWidget);
        expect(tester.takeException(), isNull);
        picker.next = null;
        await tester.ensureVisible(find.text('Fotoğrafı değiştir'));
        await tester.tap(find.text('Fotoğrafı değiştir'));
        await tester.pumpAndSettle();
        await tester.tap(find.text('Galeriden seç'));
        await tester.pumpAndSettle();
        expect(picker.sources, hasLength(2));
        expect(photo, findsOneWidget);
        expect(tester.takeException(), isNull);
        await tester.pumpWidget(const SizedBox());
        await tester.pump();
      },
    );
  }
  Future<(FoodTestApi, FoodMealTestApi, FoodAnalysisController)> openResult(
    WidgetTester tester, {
    FoodAnalysis? analysis,
    FoodMatches? matches,
  }) async {
    final session = MealTestSession();
    final api = FoodTestApi(session);
    if (analysis != null) api.current = analysis;
    if (matches != null) api.candidates = matches;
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
    return (api, meals, c);
  }

  Future<void> tap(WidgetTester tester, Finder target) async {
    await tester.ensureVisible(target);
    await tester.pumpAndSettle();
    await tester.tap(target);
    await tester.pumpAndSettle();
  }

  testWidgets('one tap on a portion brings values; saving is the consent', (
    tester,
  ) async {
    final (api, meals, c) = await openResult(tester);
    // Recognition alone never chooses a food or an amount.
    expect(c.items.single.food, isNull);
    expect(find.text('Ne kadar yedin?'), findsOneWidget);
    expect(find.text('Kalori henüz yok'), findsOneWidget);
    await tap(tester, find.text('1 muz · 115 g'));
    expect(api.lastPreview!.single.portionAmount, 1);
    await tap(tester, find.byTooltip('Muz, olgun artır'));
    expect(find.text('1,5 muz'), findsOneWidget);
    await tester.pump(const Duration(milliseconds: 400));
    await tester.pumpAndSettle();
    expect(api.lastPreview!.single.portionAmount, 1.5);
    expect(meals.creates, 0);
    expect(c.confirmed, isFalse);
    await tester.tap(find.text('Öğünü kaydet'));
    await tester.pump();
    expect(meals.creates, 1);
    expect(meals.lastBody!['isConfirmed'], isTrue);
    expect(
      ((meals.lastBody!['items'] as List).single as Map).containsKey(
        'caloriesKcal',
      ),
      isFalse,
    );
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('saving waits until the server has calculated the values', (
    tester,
  ) async {
    final (api, meals, _) = await openResult(tester);
    await tester.ensureVisible(find.text('1 muz · 115 g'));
    await tester.pump(const Duration(milliseconds: 400));
    api.pendingPreview = Completer<FoodPreview>().future;
    await tester.tap(find.text('1 muz · 115 g'));
    await tester.pump(const Duration(milliseconds: 400));
    await tester.pump();
    expect(find.text('112 kcal'), findsNWidgets(2));
    await tester.tap(find.text('Hesaplanıyor…'));
    await tester.pump();
    expect(meals.creates, 0);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('an unlisted food stays honest and can be replaced by search', (
    tester,
  ) async {
    final (api, _, c) = await openResult(
      tester,
      matches: FoodMatches(matchesJson(status: 'unmatched')),
    );
    expect(find.textContaining('Listemizde bulamadık'), findsOneWidget);
    await tap(tester, find.text('Benzerini seç'));
    expect(find.byType(FoodSearch), findsOneWidget);
    expect(api.searches, 1);
    await tap(tester, find.text('Muz, olgun'));
    expect(c.items.single.food!.id, foodId);
    expect(c.items.single.suggestionIndex, 0);
    expect(find.text('1 muz'), findsOneWidget);
    // The same food cannot be listed twice.
    await tap(tester, find.text('Yemek ekle'));
    await tester.enterText(find.byType(TextField).last, 'muz');
    await tester.pumpAndSettle();
    await tap(tester, find.text('Muz, olgun').last);
    expect(c.items, hasLength(1));
    expect(find.textContaining('zaten listede'), findsOneWidget);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('an unlisted name falls back to similar listed foods', (
    tester,
  ) async {
    final (api, _, _) = await openResult(tester);
    api.listed = {'Tavuk Göğsü'};
    Future<void> open(String query) async {
      await tester.pumpWidget(
        MaterialApp(
          home: Scaffold(
            body: FoodSearch(
              key: ValueKey(query),
              api: api,
              query: query,
              onPicked: (_) {},
            ),
          ),
        ),
      );
      await tester.pump(const Duration(milliseconds: 400));
      await tester.pumpAndSettle();
    }

    await open('Izgara Tavuk Göğsü');
    expect(api.queries, ['Izgara Tavuk Göğsü', 'Tavuk Göğsü']);
    expect(find.textContaining('Buna benzeyenler'), findsOneWidget);
    expect(find.byType(ListTile), findsOneWidget);
    api.queries.clear();
    await open('Çok Uzun Bir Yemek Adı');
    expect(api.queries.length, 4);
    expect(find.byType(ListTile), findsNothing);
    expect(find.textContaining('Listemizde bulamadık'), findsOneWidget);
    api.queries.clear();
    await open('Tavuk Göğsü');
    expect(api.queries, ['Tavuk Göğsü']);
    expect(find.textContaining('Buna benzeyenler'), findsNothing);
  });
  testWidgets('an uncertain save keeps the check next to the button', (
    tester,
  ) async {
    final (_, meals, _) = await openResult(tester);
    await tap(tester, find.text('1 muz · 115 g'));
    await tester.pump(const Duration(milliseconds: 400));
    await tester.pumpAndSettle();
    meals.failure = const MealLogApiException('Ağ', uncertain: true);
    await tester.tap(find.text('Öğünü kaydet'));
    await tester.pumpAndSettle();
    expect(find.text('Kaydı kontrol et').hitTestable(), findsOneWidget);
    await tester.tap(find.text('Öğünü kaydet'));
    await tester.pump();
    expect(meals.creates, 1);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('a name without a listed food can still be added', (
    tester,
  ) async {
    final (_, _, c) = await openResult(tester);
    await tap(tester, find.text('Yemek ekle'));
    await tester.enterText(find.byType(TextField).last, 'Turşu');
    await tester.pumpAndSettle();
    await tap(tester, find.text('“Turşu” adıyla, kalorisiz ekle'));
    expect(c.items.last.name, 'Turşu');
    expect(c.items.last.food, isNull);
    await tester.pumpWidget(const SizedBox());
  });
  for (final (title, json) in [
    ('Bu fotoğraf net çıkmamış.', analysisJson(quality: 'poor')),
    ('Burada yemek göremedik.', analysisJson(assessment: 'non_food')),
    ('Bu fotoğrafa bakamadık.', analysisJson(status: 'failed')),
  ]) {
    testWidgets('explains: $title', (tester) async {
      await openResult(tester, analysis: FoodAnalysis(json));
      expect(find.text(title), findsOneWidget);
      expect(find.text('Yeniden çek'), findsOneWidget);
      expect(find.text('Kendin yaz'), findsOneWidget);
      expect(find.text('Öğünü kaydet'), findsNothing);
      await tester.pumpWidget(const SizedBox());
    });
  }
}

final photo = find.byWidgetPredicate(
  (widget) =>
      widget is Image && widget.semanticLabel == 'Seçilen yemek fotoğrafı',
);
