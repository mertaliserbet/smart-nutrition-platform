import 'dart:async';
import 'dart:typed_data';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/login_api.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/auth/session_status_page.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_controller.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_models.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_analysis_page.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/navigation/main_shell.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_api.dart';
import 'auth_session_test.dart'
    show
        ControlledApi,
        MemoryTokenStore,
        Fixture,
        verifiedUser,
        refresh0,
        refresh1,
        refresh2,
        unauthorized;
import 'food_analysis_test_support.dart';
import 'meal_log_test_support.dart' show mealId;

Future<void> _turn() => Future<void>.delayed(Duration.zero);
void main() {
  late DateTime now;
  late ControlledApi login;
  late AuthSession session;
  late FoodTestApi api;
  late FoodMealTestApi meals;
  late FoodAnalysisController flow;
  LoginUserResponse pair(String token) => LoginUserResponse(
    'synthetic.$token.signature',
    now.add(const Duration(minutes: 15)),
    token,
    DateTime.utc(2027, 2),
  );
  Future<void> renew({CurrentUserResponse? user}) async {
    login.renewals.last.result.complete(pair(refresh2));
    await _turn();
    login.me.last.result.complete(user ?? verifiedUser());
    await _turn();
  }

  Future<void> readyToConfirm() async {
    await flow.upload();
    flow.replace(
      0,
      FoodSelection(
        name: 'Muz',
        food: FoodItem(foodJson()),
        grams: 100,
        suggestionIndex: 0,
      ),
    );
    await flow.calculate();
    flow.setConfirmed(true);
    expect(flow.canConfirm, isTrue);
  }

  setUp(() async {
    now = DateTime.utc(2026, 12, 1);
    login = ControlledApi();
    session = AuthSession(
      api: login,
      store: MemoryTokenStore(
        StoredRefreshToken(refresh0, DateTime.utc(2027, 2)),
      ),
      now: () => now,
    );
    final initializing = session.initialize();
    await _turn();
    login.renewals.single.result.complete(pair(refresh1));
    await _turn();
    login.me.single.result.complete(verifiedUser());
    await initializing;
    api = FoodTestApi(session);
    meals = FoodMealTestApi(session);
    flow = FoodAnalysisController(
      api,
      meals,
      pollInterval: const Duration(hours: 1),
    );
    flow.setImage(FoodImage(Uint8List.fromList([1]), 'image/jpeg'));
  });
  tearDown(() {
    flow.dispose();
    session.dispose();
  });

  test(
    'safe same-account renewal keeps analysis ID and draft, blocks access and invalidates preview',
    () async {
      await readyToConfirm();
      final identity = session.accountContinuity, key = flow.requestId;
      flow.setMetadata(text: 'Sentetik öğün notu');
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      expect(session.user, isNull);
      expect(flow.authorized, isFalse);
      expect(flow.authenticationPaused, isTrue);
      expect(identical(identity, session.accountContinuity), isTrue);
      expect(flow.analysisId, analysisId);
      expect(flow.image, isNotNull);
      expect(flow.items.single.grams, 100);
      expect(flow.preview, isNull);
      expect(flow.confirmed, isFalse);
      await flow.confirm();
      expect(meals.creates, 0);
      await renew();
      expect(session.isAuthenticated, isTrue);
      expect(flow.authorized, isTrue);
      expect(flow.requestId, key);
      expect(flow.note, 'Sentetik öğün notu');
      expect(flow.items.single.grams, 100);
      expect(api.uploads, 1);
      expect(flow.preview, isNull);
      expect(meals.creates, 0);
    },
  );
  test(
    'a read finishing during suspension does not leave busy locked',
    () async {
      await flow.upload();
      final pending = Completer<FoodAnalysis>();
      api.pendingRead = pending.future;
      final reading = flow.refresh();
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      pending.complete(FoodAnalysis(analysisJson()));
      await reading;
      expect(flow.busy, isFalse);
      expect(flow.analysisId, analysisId);
      await renew();
      await _turn();
      expect(flow.busy, isFalse);
      expect(flow.authorized, isTrue);
      expect(api.uploads, 1);
    },
  );
  test(
    'lost MealLog confirmation survives safe renewal and reconciles through GET with no second POST',
    () async {
      await readyToConfirm();
      final pending = Completer<MealLog>();
      meals.pendingCreate = pending.future;
      final saving = flow.confirm();
      expect(meals.creates, 1);
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      pending.completeError(
        const MealLogApiException('Bağlantı kesildi.', uncertain: true),
      );
      await saving;
      expect(flow.confirmationUncertain, isTrue);
      expect(flow.busy, isFalse);
      expect(flow.saved, isNull);
      api.candidates = FoodMatches(matchesJson(mealId: mealId));
      await renew();
      await _turn();
      expect(flow.saved?.id, mealId);
      expect(meals.creates, 1);
      expect(meals.reads, 1);
      await flow.confirm();
      expect(meals.creates, 1);
    },
  );
  test(
    'an absent meal after renewed authentication remains uncertain and cannot be resubmitted',
    () async {
      await readyToConfirm();
      meals.failure = const MealLogApiException('Lost', uncertain: true);
      await flow.confirm();
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      await renew();
      await _turn();
      expect(flow.confirmationUncertain, isTrue);
      expect(flow.saved, isNull);
      await flow.confirm();
      expect(meals.creates, 1);
    },
  );
  test('terminal refresh rejection purges analysis, ID and draft', () async {
    await flow.upload();
    now = now.add(const Duration(minutes: 16));
    session.checkExpiry();
    await _turn();
    login.renewals.last.result.completeError(unauthorized);
    await _turn();
    await _turn();
    expect(session.accountContinuity, isNull);
    expect(flow.image, isNull);
    expect(flow.analysisId, isNull);
    expect(flow.items, isEmpty);
  });
  test(
    'identity mismatch on a refresh is rejected instead of revealing another account',
    () async {
      await flow.upload();
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      await renew(
        user: const CurrentUserResponse(
          id: '51111111-1111-4111-8111-111111111111',
          email: 'other@example.test',
          displayName: null,
          role: 'client',
          isEmailVerified: true,
        ),
      );
      await _turn();
      expect(session.isAuthenticated, isFalse);
      expect(session.accountContinuity, isNull);
      expect(flow.image, isNull);
      expect(flow.analysisId, isNull);
      expect(flow.authorized, isFalse);
    },
  );
  test(
    'ambiguous refresh-token rotation requires sign-in and cannot retain food data',
    () async {
      await flow.upload();
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      login.renewals.last.result.completeError(
        const LoginApiException('Yenileme yanıtı kayboldu.'),
      );
      await _turn();
      expect(session.phase, SessionPhase.reauthenticate);
      expect(session.accountContinuity, isNull);
      expect(flow.image, isNull);
    },
  );
  test(
    'ambiguous proactive rotation keeps valid access only until expiry, then purges the analysis',
    () async {
      await flow.upload();
      final renewing = session.refresh();
      await _turn();
      login.renewals.last.result.completeError(
        const LoginApiException('Yenileme yanıtı kayboldu.'),
      );
      await renewing;
      expect(session.isAuthenticated, isTrue);
      expect(flow.analysisId, analysisId);
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      expect(session.phase, SessionPhase.reauthenticate);
      expect(session.accountContinuity, isNull);
      expect(flow.image, isNull);
      expect(flow.analysisId, isNull);
      expect(login.renewals.length, 2);
    },
  );
  test(
    'a received token pair with temporarily unreachable me can be safely retried',
    () async {
      await flow.upload();
      final marker = session.accountContinuity;
      now = now.add(const Duration(minutes: 16));
      session.checkExpiry();
      await _turn();
      login.renewals.last.result.complete(pair(refresh2));
      await _turn();
      login.me.last.result.completeError(
        const LoginApiException('Bağlantı kesildi.'),
      );
      await _turn();
      expect(session.phase, SessionPhase.retry);
      expect(session.accountContinuity, same(marker));
      expect(flow.analysisId, analysisId);
      final renewing = session.refresh();
      await _turn();
      login.me.last.result.complete(verifiedUser());
      await renewing;
      expect(login.renewals.length, 2);
      expect(flow.authorized, isTrue);
      expect(api.uploads, 1);
    },
  );
  testWidgets(
    'protected route remains mounted but invisible across safe same-account verification; logout removes it',
    (tester) async {
      final f = await Fixture.start(tester);
      await f.finishRestore(tester);
      final foodApi = FoodTestApi(f.session),
          mealApi = FoodMealTestApi(f.session);
      final controller = FoodAnalysisController(foodApi, mealApi);
      controller.setImage(await foodTestImage());
      await controller.upload();
      unawaited(
        Navigator.of(tester.element(find.byType(MainShell))).push<void>(
          MaterialPageRoute(
            builder: (_) => FoodAnalysisPage(
              controller: controller,
              picker: FoodTestPicker(),
            ),
          ),
        ),
      );
      await tester.pumpAndSettle();
      final state = tester.state(find.byType(FoodAnalysisPage));
      final checking = f.session.refreshUser();
      await tester.pump();
      f.api.me.last.onUnauthorized!();
      f.api.me.last.result.completeError(unauthorized);
      await tester.pump();
      expect(f.session.user, isNull);
      expect(find.byType(FoodAnalysisPage), findsNothing);
      expect(
        find.byType(FoodAnalysisPage, skipOffstage: false),
        findsOneWidget,
      );
      expect(find.byType(SessionStatusPage), findsOneWidget);
      expect(controller.canConfirm, isFalse);
      await f.finishRestore(tester, token: refresh2);
      await checking;
      expect(tester.state(find.byType(FoodAnalysisPage)), same(state));
      expect(controller.analysisId, analysisId);
      expect(foodApi.uploads, 1);
      await f.session.signOut();
      await tester.pumpAndSettle();
      expect(find.byType(FoodAnalysisPage, skipOffstage: false), findsNothing);
      expect(controller.image, isNull);
      await f.close(tester);
    },
  );
}
