import 'dart:async';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_api.dart';
import 'package:smart_nutrition_mobile/features/nutrition/manual_meal_log_page.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_history_page.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_detail_page.dart';
import 'food_analysis_test_support.dart';
import 'meal_log_test_support.dart';

void main() {
  late MealTestSession session;
  late MealTestApi api;
  setUp(() {
    session = MealTestSession();
    api = MealTestApi(session);
  });
  tearDown(() => session.dispose());
  Future<void> open(WidgetTester tester, Widget page) async {
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          theme: AppTheme.light,
          darkTheme: AppTheme.dark,
          home: Builder(
            builder: (context) => Scaffold(
              body: TextButton(
                onPressed: () async {
                  final saved = await Navigator.of(
                    context,
                  ).push<bool>(MaterialPageRoute<bool>(builder: (_) => page));
                  if (context.mounted && saved == true) {
                    ScaffoldMessenger.of(
                      context,
                    ).showSnackBar(const SnackBar(content: Text('Kaydedildi')));
                  }
                },
                child: const Text('Başlat'),
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('Başlat'));
    await tester.pumpAndSettle();
  }

  testWidgets(
    'typed food needs a name, positive grams and nonnegative values',
    (tester) async {
      await open(tester, ManualMealLogPage(api: api));
      expect(saveButton(tester).onPressed, isNull);
      await tapVisible(tester, find.text(typedFood));
      await tapVisible(tester, find.text('Listeye ekle'));
      expect(find.text('Yemek adını gir.'), findsOneWidget);
      await tester.enterText(mealField('Yemek adı'), 'Sentetik öğün');
      for (final bad in ['0', '-1', 'NaN', 'Infinity', '1e3', '12,3,4']) {
        await tester.enterText(mealField('Miktar (gram)'), bad);
        await tapVisible(tester, find.text('Listeye ekle'));
        expect(find.textContaining('Sıfırdan büyük'), findsOneWidget);
      }
      await tester.enterText(mealField('Miktar (gram)'), '');
      await tester.enterText(mealField('Protein (g)'), '-1');
      await tapVisible(tester, find.text('Listeye ekle'));
      expect(find.text('Sıfır veya daha büyük bir sayı gir.'), findsOneWidget);
      expect(api.creates, 0);
    },
  );
  testWidgets('a searched food fills its values and follows the amount', (
    tester,
  ) async {
    final foods = FoodTestApi(session);
    await open(tester, ManualMealLogPage(api: api, foodApi: foods));
    await tester.enterText(find.byType(TextField).first, 'muz');
    await tester.pump(const Duration(milliseconds: 100));
    await tester.enterText(find.byType(TextField).first, 'muz o');
    await tester.pumpAndSettle();
    expect(foods.searches, 1);
    // 97 kcal per 100 g and one banana of 115 g.
    expect(find.text('112 kcal'), findsOneWidget);
    await tapVisible(tester, find.text('Muz, olgun'));
    expect(find.text('1 muz'), findsOneWidget);
    await tapVisible(tester, find.byTooltip('Muz, olgun artır'));
    expect(find.text('1,5 muz'), findsOneWidget);
    expect(find.text('167 kcal'), findsNWidgets(2));
    await tapVisible(tester, find.text('Öğünü kaydet'));
    final item = (api.lastBody!['items'] as List).single as Map;
    expect(item, {
      'displayName': 'Muz, olgun',
      'quantityGrams': 172.5,
      'caloriesKcal': 167.32,
      'proteinGrams': 1.28,
      'carbsGrams': null,
      'fatGrams': 0,
      'isEstimated': true,
    });
    expect(api.lastBody!['source'], 'manual');
  });
  testWidgets('grams replace the portion and a failed search can be retried', (
    tester,
  ) async {
    final foods = FoodTestApi(session)
      ..searchError = const FoodApiException('Bağlantı kurulamadı.');
    await open(tester, ManualMealLogPage(api: api, foodApi: foods));
    await tester.enterText(find.byType(TextField).first, 'muz');
    await tester.pumpAndSettle();
    expect(find.text('Bağlantı kurulamadı.'), findsOneWidget);
    foods.searchError = null;
    await tapVisible(tester, find.text('Yeniden dene'));
    await tapVisible(tester, find.text('Muz, olgun'));
    await tapVisible(tester, find.text('Düzenle'));
    await tester.enterText(find.byType(TextField).last, '0');
    await tapVisible(tester, find.text('Uygula'));
    expect(find.textContaining('Sıfırdan büyük'), findsOneWidget);
    await tester.enterText(find.byType(TextField).last, '200');
    await tapVisible(tester, find.text('Uygula'));
    expect(find.text('194 kcal'), findsNWidgets(2));
    expect(find.text('200 g · pişmeden önce'), findsOneWidget);
    await tapVisible(tester, find.text('Çıkar'));
    expect(saveButton(tester).onPressed, isNull);
  });
  testWidgets('creates once with comma numbers, nulls, UTC and no clientId', (
    tester,
  ) async {
    final pending = Completer<MealLog>();
    api.pendingCreate = pending.future;
    await open(tester, ManualMealLogPage(api: api));
    await tapVisible(tester, find.widgetWithText(ChoiceChip, 'Öğle'));
    await tapVisible(tester, find.text(typedFood));
    await tester.enterText(mealField('Yemek adı'), 'Sentetik öğün');
    await tester.enterText(mealField('Miktar (gram)'), '125,5');
    await tester.enterText(mealField('Kalori (kcal)'), '0');
    await tester.enterText(mealField('Protein (g)'), '12,5');
    await tapVisible(tester, find.text('Listeye ekle'));
    await tapVisible(tester, find.text('Not ekle'));
    await tester.enterText(mealField('Not'), 'Sentetik not');
    await tester.tap(find.text('Öğünü kaydet'));
    await tester.pump();
    expect(api.creates, 1);
    expect(find.byType(CircularProgressIndicator), findsOneWidget);
    expect(saveButton(tester).onPressed, isNull);
    final body = api.lastBody!;
    expect(body.containsKey('clientId'), isFalse);
    expect(body['source'], 'manual');
    expect(body['mealType'], 'lunch');
    expect(DateTime.parse(body['consumedAt'] as String).isUtc, isTrue);
    final item = (body['items'] as List).single as Map<String, Object?>;
    expect(item['quantityGrams'], 125.5);
    expect(item['caloriesKcal'], 0);
    expect(item['proteinGrams'], 12.5);
    expect(item['carbsGrams'], isNull);
    expect(body['note'], 'Sentetik not');
    pending.complete(sampleMeal());
    await tester.pumpAndSettle();
    expect(find.text('Kaydedildi'), findsOneWidget);
  });
  testWidgets(
    'edit preserves every existing item and omits source and unchanged items',
    (tester) async {
      await open(tester, ManualMealLogPage(api: api, initial: sampleMeal()));
      expect(find.text('Sentetik çorba'), findsOneWidget);
      await tapVisible(tester, find.text('Not ekle'));
      await tester.enterText(mealField('Not'), 'Düzeltilen not');
      await tapVisible(tester, find.text('Öğünü kaydet'));
      expect(api.updates, 1);
      expect(api.lastBody!.containsKey('items'), isFalse);
      expect(api.lastBody!.containsKey('source'), isFalse);
      expect(api.lastBody!['note'], 'Düzeltilen not');
    },
  );
  testWidgets('a new amount scales saved values until they are typed over', (
    tester,
  ) async {
    final saved = sampleMeal();
    final meal = MealLog(
      id: saved.id,
      clientId: saved.clientId,
      mealType: saved.mealType,
      consumedAt: saved.consumedAt,
      createdAt: saved.createdAt,
      source: 'manual',
      items: [
        MealLogItem(
          id: saved.items.single.id,
          mealLogId: saved.id,
          displayName: 'Pilav',
          isEstimated: true,
          quantityGrams: 200,
          caloriesKcal: 343.28,
          proteinGrams: 5,
        ),
      ],
    );
    await open(tester, ManualMealLogPage(api: api, initial: meal));
    await tapVisible(tester, find.text('Düzenle'));
    await tester.enterText(mealField('Protein (g)'), '9');
    await tester.enterText(mealField('Miktar (gram)'), '100');
    await tapVisible(tester, find.text('Uygula'));
    await tapVisible(tester, find.text('Öğünü kaydet'));
    final item = (api.lastBody!['items'] as List).single as Map;
    expect(item['quantityGrams'], 100);
    expect(item['caloriesKcal'], 171.64);
    expect(item['proteinGrams'], 9);
    expect(item['carbsGrams'], isNull);
  });
  testWidgets('editing one saved food sends the complete new list', (
    tester,
  ) async {
    await open(tester, ManualMealLogPage(api: api, initial: sampleMeal()));
    await tapVisible(tester, find.text('Düzenle'));
    expect(find.text('12,5'), findsOneWidget);
    await tester.enterText(mealField('Kalori (kcal)'), '90');
    await tapVisible(tester, find.text('Uygula'));
    await tapVisible(tester, find.text('Öğünü kaydet'));
    final item = (api.lastBody!['items'] as List).single as Map;
    expect(item['caloriesKcal'], 90);
    expect(item['proteinGrams'], 12.5);
    expect(item['carbsGrams'], isNull);
    expect(item['isEstimated'], isTrue);
  });
  testWidgets(
    'supports multiple items without dropping fields or unknown values',
    (tester) async {
      await open(tester, ManualMealLogPage(api: api));
      await tapVisible(tester, find.widgetWithText(ChoiceChip, 'Diğer'));
      await addTyped(tester, 'İlk besin');
      await addTyped(tester, 'İkinci besin');
      expect(find.text('Kalori henüz yok'), findsOneWidget);
      await tapVisible(tester, find.text('Öğünü kaydet'));
      expect((api.lastBody!['items'] as List).length, 2);
      expect(api.lastBody!['mealType'], 'other');
      expect(
        ((api.lastBody!['items'] as List).first as Map)['quantityGrams'],
        isNull,
      );
    },
  );
  testWidgets(
    'ambiguous mutation does not replay and keeps duplicate submission disabled',
    (tester) async {
      api.failure = const MealLogApiException(
        'Bağlantı kesildi.',
        uncertain: true,
      );
      await open(tester, ManualMealLogPage(api: api, initial: sampleMeal()));
      await tapVisible(tester, find.text('Öğünü kaydet'));
      expect(api.updates, 1);
      expect(find.textContaining('emin olamadık'), findsOneWidget);
      expect(saveButton(tester).onPressed, isNull);
      expect(find.text('Sentetik çorba'), findsOneWidget);
    },
  );
  testWidgets(
    'successful save finishing in background cannot be submitted twice',
    (tester) async {
      final pending = Completer<MealLog>();
      api.pendingCreate = pending.future;
      await open(tester, ManualMealLogPage(api: api));
      await addTyped(tester, 'Sentetik öğün');
      await tester.tap(find.text('Öğünü kaydet'));
      await tester.pump();
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      await tester.pump();
      pending.complete(sampleMeal());
      await tester.pump();
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await tester.pumpAndSettle();
      expect(api.creates, 1);
      expect(find.text('Öğünün kaydedildi.'), findsOneWidget);
      expect(saveButton(tester).onPressed, isNull);
    },
  );
  testWidgets(
    'changing account discards the earlier account history response',
    (tester) async {
      final pending = Completer<MealLogPage>();
      api.pendingList = pending.future;
      // Open without settling the pending loading animation.
      await tester.pumpWidget(
        AuthSessionScope(
          session: session,
          child: MaterialApp(home: MealLogHistoryPage(api: api)),
        ),
      );
      await tester.pump();
      expect(find.byType(LinearProgressIndicator), findsOneWidget);
      api.pendingList = null;
      api.rows = [];
      session.changeOwner();
      await tester.pump();
      pending.complete((items: [sampleMeal()], totalCount: 1));
      await tester.pumpAndSettle();
      expect(find.textContaining('Sentetik çorba'), findsNothing);
      expect(find.textContaining('Henüz öğün yok.'), findsOneWidget);
    },
  );
  testWidgets(
    'history shows real empty, error, retry and detail; delete refreshes list',
    (tester) async {
      await open(tester, MealLogHistoryPage(api: api));
      expect(find.textContaining('Sentetik çorba'), findsOneWidget);
      await tester.tap(find.byType(ListTile));
      await tester.pumpAndSettle();
      expect(find.byType(MealLogDetailPage), findsOneWidget);
      expect(find.text('Kalori: 0 kcal'), findsOneWidget);
      expect(find.text('Miktar: Belirtilmemiş'), findsOneWidget);
      await tapVisible(tester, find.text('Öğünü sil'));
      await tester.tap(find.text('Vazgeç'));
      await tester.pumpAndSettle();
      expect(api.deletes, 0);
      await tapVisible(tester, find.text('Öğünü sil'));
      await tester.tap(find.text('Sil'));
      await tester.pumpAndSettle();
      expect(api.deletes, 1);
      expect(find.textContaining('Henüz öğün yok.'), findsOneWidget);
      expect(api.pages.length, 2);
      api.failure = const MealLogApiException('Öğün servisi kapalı.');
      await tapVisible(tester, find.text('Geçmişi yenile'));
      expect(find.text('Öğün servisi kapalı.'), findsOneWidget);
      expect(find.textContaining('Henüz öğün yok.'), findsNothing);
      api.failure = null;
      await tapVisible(tester, find.text('Geçmişi yenile'));
      expect(find.textContaining('Henüz öğün yok.'), findsOneWidget);
    },
  );
  testWidgets(
    'delete failure hides old content and requires a new GET before retry',
    (tester) async {
      await open(tester, MealLogDetailPage(id: mealId, api: api));
      api.failure = const MealLogApiException(
        'Silme sonucu belirsiz.',
        uncertain: true,
      );
      await tapVisible(tester, find.text('Öğünü sil'));
      await tester.tap(find.text('Sil'));
      await tester.pumpAndSettle();
      expect(api.deletes, 1);
      expect(find.text('Sentetik çorba'), findsNothing);
      expect(find.text('Öğünü sil'), findsNothing);
      api.failure = null;
      await tapVisible(tester, find.text('Durumu yenile'));
      expect(api.reads, 2);
      expect(find.text('Sentetik çorba'), findsOneWidget);
    },
  );
  testWidgets(
    'owner change rejects late history response and background hides health data',
    (tester) async {
      await open(tester, MealLogHistoryPage(api: api));
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      await tester.pump();
      expect(find.textContaining('Sentetik çorba'), findsNothing);
      final pending = Completer<MealLogPage>();
      api.pendingList = pending.future;
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await tester.pump();
      session.end();
      await tester.pump();
      pending.complete((items: [sampleMeal()], totalCount: 1));
      await tester.pumpAndSettle();
      expect(find.textContaining('Sentetik çorba'), findsNothing);
      expect(find.textContaining('oturumunuz doğrulanmalıdır'), findsOneWidget);
    },
  );
  for (final brightness in Brightness.values) {
    for (final size in [const Size(320, 568), const Size(568, 320)]) {
      testWidgets(
        'form remains usable at $size ${brightness.name} with large text',
        (tester) async {
          tester.view.devicePixelRatio = 1;
          tester.view.physicalSize = size;
          tester.platformDispatcher.textScaleFactorTestValue = 1.5;
          tester.platformDispatcher.platformBrightnessTestValue = brightness;
          addTearDown(tester.view.resetPhysicalSize);
          addTearDown(tester.view.resetDevicePixelRatio);
          addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
          addTearDown(
            tester.platformDispatcher.clearPlatformBrightnessTestValue,
          );
          await open(tester, ManualMealLogPage(api: api));
          await tapVisible(tester, find.text(typedFood));
          for (final label in ['Yemek adı', 'Miktar (gram)', 'Protein (g)']) {
            await tester.ensureVisible(mealField(label));
            await tester.pumpAndSettle();
            expect(mealField(label).hitTestable(), findsOneWidget);
            expect(tester.takeException(), isNull);
          }
          await tester.enterText(mealField('Yemek adı'), 'Sentetik öğün');
          await tapVisible(tester, find.text('Listeye ekle'));
          await tapVisible(tester, find.text('Not ekle'));
          expect(tester.takeException(), isNull);
          await tapVisible(tester, find.text('Öğünü kaydet'));
          expect(api.creates, 1);
          expect(tester.takeException(), isNull);
        },
      );
    }
  }
}

const typedFood = 'Listede yok, değerini ben gireyim';
FilledButton saveButton(WidgetTester tester) =>
    tester.widget(find.byType(FilledButton).last);
Future<void> addTyped(WidgetTester tester, String name) async {
  await tapVisible(tester, find.text(typedFood));
  await tester.enterText(mealField('Yemek adı'), name);
  await tapVisible(tester, find.text('Listeye ekle'));
}

Finder mealField(String label) => find.ancestor(
  of: find.byWidgetPredicate(
    (widget) => widget is TextField && widget.decoration?.labelText == label,
  ),
  matching: find.byType(TextFormField),
);
Future<void> tapVisible(WidgetTester tester, Finder target) async {
  FocusManager.instance.primaryFocus?.unfocus();
  await tester.pumpAndSettle();
  await Scrollable.ensureVisible(tester.element(target), alignment: 0.5);
  await tester.pumpAndSettle();
  await tester.tap(target);
  await tester.pumpAndSettle();
}
