// Opt-in Android emulator probe. Requires the dedicated temporary M11 API.
// Uses a synthetic picker handoff and a synthetic server-side Gemini response;
// native permission dialogs and physical camera hardware are not exercised.
import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:flutter/foundation.dart' show debugPrintSynchronously;
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_api.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_controller.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_page.dart';
import 'package:smart_nutrition_mobile/features/home/dashboard_data.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'food_analysis_test_support.dart' show FoodTestPicker, foodTestImage;

Future<void> main() async {
  final binding = WidgetsFlutterBinding.ensureInitialized();
  final driver = LiveWidgetController(binding);
  final session = AuthSession(store: _ProbeStore());
  final errors = <String>[];
  FlutterError.onError = (details) {
    errors.add(details.exception.runtimeType.toString());
  };
  void check(bool condition, String code) {
    if (!condition) throw StateError(code);
  }

  try {
    const enabled = bool.fromEnvironment('M11_ISOLATED_PROBE');
    check(enabled, 'isolated_probe_opt_in_required');
    await session.initialize();
    check(
      await session.signIn(
        email: 'm11-e2e@example.test',
        password: 'SyntheticM11!pass987',
      ),
      'login',
    );
    final api = FoodAnalysisApi(session), meals = MealLogApi(session);
    check((await meals.list()).totalCount == 0, 'empty_test_account');
    final flow = FoodAnalysisController(api, meals);
    final picker = FoodTestPicker()..next = await foodTestImage();
    bool saved = false;
    runApp(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          theme: AppTheme.light,
          home: Builder(
            builder: (context) => Scaffold(
              body: Center(
                child: TextButton(
                  onPressed: () async {
                    saved =
                        await Navigator.of(context).push<bool>(
                          MaterialPageRoute(
                            builder: (_) => FoodAnalysisPage(
                              controller: flow,
                              picker: picker,
                            ),
                          ),
                        ) ==
                        true;
                  },
                  child: const Text('Sentetik M11 testini aç'),
                ),
              ),
            ),
          ),
        ),
      ),
    );
    await driver.pump(const Duration(milliseconds: 200));
    await driver.pumpAndSettle();
    await driver.tap(find.text('Sentetik M11 testini aç'));
    await driver.pumpAndSettle();
    final scroll = find
        .descendant(
          of: find.byType(FoodAnalysisPage),
          matching: find.byType(Scrollable),
        )
        .first;
    Future<void> see(Finder f) async {
      for (var i = 0; i < 25 && f.evaluate().isEmpty; i++) {
        await driver.drag(scroll, const Offset(0, -250));
        await driver.pumpAndSettle();
      }
      check(f.evaluate().length == 1, 'visible_control');
      await driver.ensureVisible(f);
      await driver.pumpAndSettle();
    }

    await driver.tap(find.text('Galeriden seç'));
    await driver.pumpAndSettle();
    check(
      flow.image != null && flow.analysisId == null,
      'preview_before_upload',
    );
    await see(find.text('Fotoğrafı analize gönder'));
    await driver.tap(find.text('Fotoğrafı analize gönder'));
    for (var i = 0; i < 90 && flow.analysis?.terminal != true; i++) {
      await driver.pump(const Duration(milliseconds: 500));
      await Future<void>.delayed(const Duration(milliseconds: 100));
    }
    await driver.pumpAndSettle();
    check(flow.usable, 'analysis_completed');
    check(
      flow.matches?.matches.single.status == 'ambiguous',
      'ambiguous_candidates',
    );
    check(flow.items.single.food == null, 'no_automatic_candidate');
    check((await meals.list()).totalCount == 0, 'no_automatic_meal');
    await see(find.text('Besin / miktar düzenle'));
    await driver.tap(find.text('Besin / miktar düzenle'));
    await driver.pumpAndSettle();
    await driver.tap(find.text('Katalogdan seç / değiştir'));
    await driver.pumpAndSettle();
    await driver.tap(find.text('Muz, olgun veya az olgun'));
    await driver.pumpAndSettle();
    await driver.tap(find.text('Miktar bilinmiyor'));
    await driver.pumpAndSettle();
    await driver.tap(find.text('Doğruladığım gramaj').last);
    await driver.pumpAndSettle();
    final quantity = find.widgetWithText(
      TextFormField,
      'Doğruladığım miktar (g)',
    );
    driver.widget<TextFormField>(quantity).controller!.text = '100';
    await driver.ensureVisible(find.text('Seçimi uygula'));
    await driver.tap(find.text('Seçimi uygula'));
    await driver.pumpAndSettle();
    await see(find.text('Besin değerlerini hesapla'));
    await driver.tap(find.text('Besin değerlerini hesapla'));
    for (var i = 0; i < 30 && flow.preview == null; i++) {
      await driver.pump(const Duration(milliseconds: 200));
      await Future<void>.delayed(const Duration(milliseconds: 100));
    }
    await driver.pumpAndSettle();
    check(flow.preview?.totals.first.known == 97, 'server_calories');
    check(flow.preview?.partial == false, 'complete_preview');
    final analysisId = flow.analysisId!;
    final inputs = flow.items.map((i) => i.toJson()).toList();
    await see(find.text('Onayla ve öğünü kaydet'));
    check(
      driver
              .widget<FilledButton>(
                find.widgetWithText(FilledButton, 'Onayla ve öğünü kaydet'),
              )
              .onPressed ==
          null,
      'explicit_consent_required',
    );
    await driver.ensureVisible(find.byType(CheckboxListTile));
    await driver.tap(find.byType(CheckboxListTile));
    await driver.pumpAndSettle();
    await see(find.text('Onayla ve öğünü kaydet'));
    await driver.tap(find.text('Onayla ve öğünü kaydet'));
    for (var i = 0; i < 50 && !saved; i++) {
      await driver.pump(const Duration(milliseconds: 200));
      await Future<void>.delayed(const Duration(milliseconds: 100));
    }
    check(saved, 'saved_navigation_result');
    final page = await meals.list();
    check(page.totalCount == 1, 'meal_history_updated');
    final meal = await meals.get(page.items.single.id);
    check(
      meal.source == 'ai_assisted' && meal.foodAnalysisId == analysisId,
      'meal_source',
    );
    final now = DateTime.now();
    final from = DateTime(now.year, now.month, now.day);
    final daily = DashboardMeals(
      await meals.forRange(
        from: from,
        to: DateTime(now.year, now.month, now.day + 1),
      ),
    );
    check(
      daily.calories.value == 97 && daily.calories.missing == 0,
      'dashboard_summary',
    );
    var duplicate = false;
    try {
      await meals.create({
        'mealType': 'lunch',
        'consumedAt': now.toUtc().toIso8601String(),
        'source': 'ai_assisted',
        'foodAnalysisId': analysisId,
        'isConfirmed': true,
        'items': inputs,
      });
    } on MealLogApiException catch (e) {
      duplicate = e.statusCode == 409;
    }
    check(duplicate, 'duplicate_confirmation_409');
    check(errors.isEmpty, 'renderer_errors');
    debugPrintSynchronously(
      'M11_E2E_RESULT ${jsonEncode({'passed': true, 'transport': 'HTTPS', 'provider': 'synthetic', 'mealCount': page.totalCount, 'caloriesKcal': daily.calories.value, 'proteinGrams': daily.protein.value, 'carbsGrams': daily.carbs.value, 'fatGrams': daily.fat.value, 'duplicateStatus': 409, 'googleCalls': 0})}',
    );
  } catch (e) {
    debugPrintSynchronously(
      'M11_E2E_RESULT ${jsonEncode({'passed': false, 'errorType': e.runtimeType.toString(), 'check': e is StateError ? e.message : null, 'rendererErrors': errors})}',
    );
  } finally {
    session.dispose();
  }
}

class _ProbeStore implements RefreshTokenStore {
  StoredRefreshToken? value;
  @override
  Future<StoredRefreshToken?> read() async => value;
  @override
  Future<void> write(StoredRefreshToken v) async {
    value = v;
  }

  @override
  Future<void> clear() async {
    value = null;
  }
}
