import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/home/dashboard_data.dart';
import 'package:smart_nutrition_mobile/features/home/home_page.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'package:smart_nutrition_mobile/features/nutrition/nutrition_plan_api.dart';
import 'package:smart_nutrition_mobile/features/profile/profile_page.dart';
import 'package:smart_nutrition_mobile/features/progress/progress_page.dart';
import 'package:smart_nutrition_mobile/features/water/water_log_api.dart';
import 'water_test_support.dart';
import 'personal_target_test_support.dart';
import 'package:smart_nutrition_mobile/features/personal_nutrition_targets/personal_nutrition_target_api.dart';

MealLog meal({
  num? calories = 125,
  num? protein = 10,
  String name = 'Sentetik öğün',
}) => MealLog(
  id: waterId,
  clientId: waterClientId,
  mealType: 'lunch',
  consumedAt: DateTime(2026, 11, 17, 10),
  createdAt: DateTime.utc(2026, 11, 17),
  source: 'manual',
  items: [
    MealLogItem(
      id: waterId,
      mealLogId: waterId,
      displayName: name,
      isEstimated: false,
      caloriesKcal: calories,
      proteinGrams: protein,
      carbsGrams: 20,
      fatGrams: 5,
    ),
  ],
);

class _Meals extends MealLogApi {
  _Meals(super.session);
  List<MealLog> rows = [];
  Future<List<MealLog>>? result;
  MealLogApiException? failure;
  final ranges = <({DateTime from, DateTime to})>[];
  @override
  Future<List<MealLog>> forRange({
    required DateTime from,
    required DateTime to,
  }) async {
    ranges.add((from: from, to: to));
    if (failure != null) throw failure!;
    return result ?? rows;
  }
}

class _Plans extends NutritionPlanApi {
  _Plans(super.session);
  NutritionPlanResponse? value;
  Future<NutritionPlanResponse?>? result;
  NutritionPlanApiException? failure;
  int reads = 0;
  @override
  Future<NutritionPlanResponse?> active() async {
    reads++;
    if (failure != null) throw failure!;
    return result ?? value;
  }
}

void main() {
  late WaterTestSession session;
  late _Meals meals;
  late _Plans plans;
  late WaterTestApi water;
  late TargetTestApi targets;
  late DateTime now;
  setUp(() {
    session = WaterTestSession();
    meals = _Meals(session);
    plans = _Plans(session);
    water = WaterTestApi(session);
    targets = TargetTestApi(session);
    now = DateTime(2026, 11, 17, 12);
  });
  tearDown(() => session.dispose());
  Future<void> pump(
    WidgetTester tester, {
    Widget? page,
    bool settle = true,
    bool active = true,
  }) async {
    addTearDown(() async => tester.pumpWidget(const SizedBox()));
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          theme: AppTheme.light,
          home: Scaffold(
            body:
                page ??
                HomePage(
                  onViewNutrition: () {},
                  mealApi: meals,
                  planApi: plans,
                  targetApi: targets,
                  waterApi: water,
                  now: () => now,
                  active: active,
                ),
          ),
        ),
      ),
    );
    if (settle) {
      await tester.pumpAndSettle();
    } else {
      await tester.pump();
    }
  }

  Future<void> tap(WidgetTester tester, Object label) async {
    final action = label is Finder ? label : find.text(label as String);
    await Scrollable.ensureVisible(tester.element(action), alignment: 0.5);
    await tester.pumpAndSettle();
    await tester.tap(action);
    await tester.pumpAndSettle();
  }

  test('empty totals are zero, unknown nutrients remain unknown', () {
    expect(DashboardMeals([]).calories.label('kcal'), '0 kcal');
    expect(NutrientTotal.from([null]).label('g'), 'Belirtilmemiş');
    expect(NutrientTotal.from([0, null]).label('g'), '0 g · Bilinen toplam');
    expect(NutrientTotal.from([10, 2.5]).label('g'), '12,5 g');
  });
  testWidgets(
    'new user sees genuine zero consumption and no invented records or goals',
    (tester) async {
      await pump(tester);
      expect(find.text('0 kcal'), findsOneWidget);
      expect(find.text('Protein'), findsNothing);
      expect(find.text('0 ml'), findsOneWidget);
      expect(find.text('Hedef belirle'), findsNWidgets(2));
      expect(
        find.text('Henüz aktif bir beslenme programın bulunmuyor.'),
        findsOneWidget,
      );
      expect(
        find.textContaining('Bugün henüz öğün kaydın yok.'),
        findsOneWidget,
      );
      for (final fake in [
        '1680',
        '2200',
        '1250 mL',
        '2500 mL',
        'Örnek Diyetisyen',
        'Yoğurt, meyve ve ceviz',
      ]) {
        expect(find.textContaining(fake), findsNothing);
      }
      expect(meals.ranges.single.from, DateTime(2026, 11, 17));
      expect(meals.ranges.single.to, DateTime(2026, 11, 18));
    },
  );
  testWidgets(
    'real recorded values are summed; missing values are never counted as zero',
    (tester) async {
      meals.rows = [
        meal(),
        meal(calories: null, protein: null, name: 'Besin değeri eksik'),
      ];
      water.total = 750;
      await pump(tester);
      // The known total is always shown; the unknown item is counted, never zero.
      expect(
        tester.widget<Text>(find.byKey(const ValueKey('day-calories'))).data,
        '125 kcal',
      );
      expect(find.text('Kalori bilinmiyor'), findsOneWidget);
      expect(find.text('10 g'), findsNWidgets(2));
      expect(find.text('40 g'), findsOneWidget);
      expect(find.text('750 ml'), findsOneWidget);
      expect(
        find.text(
          '1 öğede kalori bilinmiyor; gerçek toplam daha yüksek olabilir.',
        ),
        findsOneWidget,
      );
      expect(find.textContaining('Bilinen toplam'), findsNothing);
    },
  );
  testWidgets(
    'loading and failed reads never appear as empty data; retries restore real zeros',
    (tester) async {
      final mealResponse = Completer<List<MealLog>>();
      final planResponse = Completer<NutritionPlanResponse?>();
      final waterResponse = Completer<num>();
      meals.result = mealResponse.future;
      plans.result = planResponse.future;
      water.pendingTotal = waterResponse.future;
      await pump(tester, settle: false);
      expect(find.text('0 kcal'), findsNothing);
      expect(find.text('0 ml'), findsNothing);
      expect(find.text('Hedef belirle'), findsNothing);
      expect(find.textContaining('Henüz öğün kaydı yok'), findsNothing);
      expect(find.byType(LinearProgressIndicator), findsWidgets);
      mealResponse.completeError(
        const MealLogApiException('Sentetik öğün bağlantı hatası'),
      );
      planResponse.completeError(
        const NutritionPlanApiException('Sentetik program bağlantı hatası'),
      );
      waterResponse.completeError(
        const WaterLogApiException('Sentetik su bağlantı hatası'),
      );
      await tester.pumpAndSettle();
      expect(find.text('0 kcal'), findsNothing);
      expect(find.text('0 ml'), findsNothing);
      expect(find.text('Hedef belirle'), findsNothing);
      expect(find.text('Hedef bilgisi alınamadı.'), findsWidgets);
      meals.result = null;
      plans.result = null;
      water.pendingTotal = null;
      await tap(tester, 'Öğünleri yenile');
      await tap(tester, 'Programı yenile');
      expect(find.text('0 kcal'), findsOneWidget);
      expect(find.text('Hedef belirle'), findsNWidgets(2));
    },
  );
  testWidgets(
    'assigned program uses API title and targets without an invented dietitian',
    (tester) async {
      plans.value = NutritionPlanResponse(
        id: waterId,
        clientId: session.owner,
        dietitianId: waterClientId,
        title: 'Gerçek API programı',
        startDate: '2026-11-17',
        endDate: null,
        dailyCaloriesTargetKcal: 1800,
        dailyWaterTargetMl: 2100,
        createdAt: now,
        versionId: waterId,
        versionNumber: 2,
        items: [],
      );
      var opened = false;
      await pump(
        tester,
        page: HomePage(
          onViewNutrition: () => opened = true,
          mealApi: meals,
          planApi: plans,
          targetApi: targets,
          waterApi: water,
          now: () => now,
        ),
      );
      expect(find.text('0 / 1.800 kcal'), findsOneWidget);
      expect(find.text('Gerçek API programı'), findsOneWidget);
      expect(find.text('0 / 2.100 ml'), findsOneWidget);
      expect(
        find.text('Diyetisyeninin atadığı program · Salt okunur'),
        findsOneWidget,
      );
      expect(find.text('Örnek Diyetisyen'), findsNothing);
      await tap(tester, find.byTooltip('Planımı aç'));
      expect(opened, isTrue);
    },
  );
  testWidgets(
    'owner change ignores late data, logout and login never retain previous consumption',
    (tester) async {
      final previousMeals = Completer<List<MealLog>>();
      final previousPlan = Completer<NutritionPlanResponse?>();
      final previousWater = Completer<num>();
      final previousTargets = Completer<PersonalNutritionTargetResponse>();
      targets.pendingRead = previousTargets.future;
      meals.result = previousMeals.future;
      plans.result = previousPlan.future;
      water.pendingTotal = previousWater.future;
      await pump(tester, settle: false);
      meals.result = null;
      plans.result = null;
      water.pendingTotal = null;
      targets.pendingRead = null;
      session.changeOwner();
      await tester.pumpAndSettle();
      previousMeals.complete([
        meal(calories: 999, name: 'Önceki kullanıcının öğünü'),
      ]);
      previousPlan.complete(null);
      previousWater.complete(999);
      previousTargets.complete(
        const PersonalNutritionTargetResponse(dailyCaloriesTargetKcal: 999),
      );
      await tester.pumpAndSettle();
      expect(find.textContaining('999'), findsNothing);
      expect(find.textContaining('Önceki kullanıcının'), findsNothing);
      expect(find.text('0 kcal'), findsOneWidget);
      expect(find.text('0 ml'), findsOneWidget);
      meals.rows = [meal(calories: 321)];
      water.total = 321;
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await tester.pumpAndSettle();
      expect(find.text('321 kcal'), findsNWidgets(2));
      session.end();
      await tester.pumpAndSettle();
      expect(find.textContaining('321'), findsNothing);
      expect(find.text('0 kcal'), findsNothing);
      meals.rows = [];
      water.total = 0;
      session.authenticated = true;
      session.changeOwner();
      await tester.pumpAndSettle();
      expect(find.text('0 kcal'), findsOneWidget);
      expect(find.text('0 ml'), findsOneWidget);
    },
  );
  testWidgets('unknown items still show known progress against the goal', (
    tester,
  ) async {
    meals.rows = [meal(), meal(calories: null, name: 'Fotoğraftan öğün')];
    targets.value = const PersonalNutritionTargetResponse(
      dailyCaloriesTargetKcal: 500,
      dailyProteinTargetGrams: null,
      dailyCarbsTargetGrams: null,
      dailyFatTargetGrams: null,
      dailyWaterTargetMl: null,
    );
    await pump(tester);
    expect(find.text('125 / 500 kcal'), findsOneWidget);
    final semantics = tester.ensureSemantics();
    expect(
      tester
          .getSemantics(find.bySemanticsLabel('Günlük enerji ilerlemesi'))
          .getSemanticsData()
          .value,
      'En az 125 / 500',
    );
    semantics.dispose();
  });
  testWidgets('only unknown items say unknown instead of an invented zero', (
    tester,
  ) async {
    meals.rows = [meal(calories: null, protein: null)];
    await pump(tester);
    expect(find.text('Bilinmiyor'), findsNWidgets(2));
    expect(find.text('0 kcal'), findsNothing);
    expect(
      find.text(
        '1 öğede kalori bilinmiyor; gerçek toplam daha yüksek olabilir.',
      ),
      findsOneWidget,
    );
  });
  testWidgets(
    'personal goals compare actual consumption and saving refreshes Dashboard',
    (tester) async {
      meals.rows = [meal()];
      water.total = 500;
      targets.value = const PersonalNutritionTargetResponse(
        dailyCaloriesTargetKcal: 500,
        dailyProteinTargetGrams: 40,
        dailyCarbsTargetGrams: 80,
        dailyFatTargetGrams: 20,
        dailyWaterTargetMl: 2000,
      );
      await pump(tester);
      expect(find.text('125 / 500 kcal'), findsOneWidget);
      expect(find.text('500 / 2.000 ml'), findsOneWidget);
      expect(find.text('10 / 40 g'), findsOneWidget);
      final semantics = tester.ensureSemantics();
      expect(
        tester
            .getSemantics(find.bySemanticsLabel('Günlük enerji ilerlemesi'))
            .getSemanticsData()
            .value,
        '125 / 500',
      );
      semantics.dispose();
      await tap(tester, find.byKey(const ValueKey('day-targets')));
      await tester.enterText(
        find.byKey(const ValueKey('dailyCaloriesTargetKcal')),
        '1000',
      );
      await tap(tester, 'Hedefleri kaydet');
      expect(targets.writes.single, {'dailyCaloriesTargetKcal': 1000});
      expect(find.text('125 / 1.000 kcal'), findsOneWidget);
      expect(targets.reads, greaterThanOrEqualTo(3));
    },
  );
  testWidgets(
    'failed target read is never no target and explicit retry recovers progress',
    (tester) async {
      targets.readFailure = const PersonalNutritionTargetApiException(
        'Sentetik hedef hatası',
      );
      await pump(tester);
      expect(find.text('Hedef bilgisi alınamadı.'), findsWidgets);
      expect(find.byType(LinearProgressIndicator), findsNothing);
      targets.readFailure = null;
      targets.value = const PersonalNutritionTargetResponse(
        dailyWaterTargetMl: 2000,
      );
      await tap(tester, 'Hedefleri yenile');
      expect(find.text('0 / 2.000 ml'), findsOneWidget);
    },
  );
  testWidgets(
    'day rollover discards previous day totals and inactive tab clears snapshots',
    (tester) async {
      now = DateTime(2026, 11, 17, 23, 59, 59);
      meals.rows = [meal()];
      water.total = 250;
      await pump(tester);
      expect(
        tester.widget<Text>(find.byKey(const ValueKey('day-calories'))).data,
        '125 kcal',
      );
      now = DateTime(2026, 11, 18);
      meals.rows = [];
      water.total = 0;
      await tester.pump(const Duration(seconds: 2));
      await tester.pumpAndSettle();
      expect(meals.ranges.last.from, DateTime(2026, 11, 18));
      expect(find.text('0 kcal'), findsOneWidget);
      expect(find.text('0 ml'), findsOneWidget);
      await pump(tester, active: false);
      expect(find.text('0 kcal'), findsNothing);
      expect(find.text('0 ml'), findsNothing);
      await pump(tester);
      expect(find.text('0 kcal'), findsOneWidget);
    },
  );
  testWidgets(
    'profile uses authenticated identity and clears it at logout; progress stays empty',
    (tester) async {
      await pump(tester, page: const ProfilePage());
      expect(find.text('synthetic@example.test'), findsOneWidget);
      expect(find.text('Diyetisyen Bul'), findsOneWidget);
      expect(find.text('Diyetisyen Profili ve Başvuru'), findsNothing);
      session.end();
      await tester.pumpAndSettle();
      expect(find.text('synthetic@example.test'), findsNothing);
      await pump(tester, page: const ProgressPage());
      expect(
        find.text('Ölçümleri görüntülemek için oturumunuz doğrulanmalıdır.'),
        findsOneWidget,
      );
      expect(find.byType(ProgressIndicator), findsNothing);
    },
  );
}
