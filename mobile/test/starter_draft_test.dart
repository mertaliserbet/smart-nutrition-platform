import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/json_api.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/register_page.dart';
import 'package:smart_nutrition_mobile/features/auth/registration_api.dart';
import 'package:smart_nutrition_mobile/features/navigation/main_shell.dart';
import 'package:smart_nutrition_mobile/features/onboarding/onboarding_page.dart';
import 'package:smart_nutrition_mobile/features/onboarding/starter_draft.dart';
import 'package:smart_nutrition_mobile/features/onboarding/starter_suggestion.dart';

import 'body_measurement_test_support.dart';
import 'day_test_support.dart';
import 'water_test_support.dart';

const _store = StarterDraftStore();
const _targetsPath = '/api/v1/personal-nutrition-targets';
const _measurementsPath = '/api/v1/body-measurements';

StarterDraft _draft({
  String email = 'Synthetic@example.test',
  DateTime? at,
  bool accepted = true,
}) => StarterDraft(
  email: email,
  weightKg: 72.5,
  recordedAt: at ?? DateTime.now(),
  caloriesKcal: accepted ? 2100 : null,
  waterMl: accepted ? 2500 : null,
);

StarterSuggestion _suggest({
  IntroGoal goal = IntroGoal.balanced,
  IntroActivity activity = IntroActivity.moderate,
  IntroSex sex = IntroSex.female,
  int age = 28,
  int height = 170,
  double weight = 72,
}) => StarterSuggestion.calculate(
  goal: goal,
  activity: activity,
  sex: sex,
  age: age,
  heightCm: height,
  weightKg: weight,
);

/// Serves the two real endpoints in memory and records every mutation.
class _Session extends WaterTestSession {
  Map<String, Object?> targets = {
    'dailyCaloriesTargetKcal': null,
    'dailyProteinTargetGrams': null,
    'dailyCarbsTargetGrams': null,
    'dailyFatTargetGrams': null,
    'dailyWaterTargetMl': null,
    'source': 'personal',
  };
  final measurements = <Map<String, Object?>>[];
  final writes = <(String, Map<String, Object?>)>[];
  bool failMeasurement = false;
  void Function()? afterTargetWrite;
  Completer<void>? gate;
  Object? continuity;
  @override
  Object? get accountContinuity => continuity;

  @override
  Future<JsonApiResponse> authorizedRequest({
    required String path,
    Map<String, Object?>? payload,
    String? profileContext,
    String? method,
    int maxResponseBytes = 65536,
  }) async {
    if (gate != null) await gate!.future;
    final route = Uri.parse(path).path;
    if (payload != null) writes.add((route, payload));
    JsonApiResponse reply(int status, Object? body) =>
        (statusCode: status, body: body, hasBody: true, retryAfter: null);
    if (route == _targetsPath) {
      if (payload != null) {
        targets = {...targets, ...payload};
        afterTargetWrite?.call();
      }
      return reply(200, Map<String, dynamic>.of(targets));
    }
    if (method == 'POST') {
      if (failMeasurement) return reply(503, null);
      measurements.add(bodyJson(weight: payload!['weightKg'] as num));
      return reply(201, measurements.last);
    }
    return reply(200, <String, dynamic>{
      'items': measurements,
      'totalCount': measurements.length,
    });
  }
}

class _RegistrationApi extends RegistrationApi {
  RegistrationApiException? failure;
  @override
  Future<void> register({
    required String displayName,
    required String email,
    required String password,
  }) async {
    if (failure != null) throw failure!;
  }
}

void main() {
  group('suggestion', () {
    test('uses Mifflin–St Jeor with activity and goal', () {
      // Resting energy: 720 + 1062.5 - 140 - 161 = 1481.5 kcal.
      expect(_suggest().caloriesKcal, 2050);
      expect(_suggest(sex: IntroSex.male).caloriesKcal, 2250);
      expect(_suggest(sex: IntroSex.unspecified).caloriesKcal, 2150);
      expect(_suggest(goal: IntroGoal.lose).caloriesKcal, 1750);
      expect(_suggest(goal: IntroGoal.gain).caloriesKcal, 2250);
      expect(_suggest(activity: IntroActivity.sitting).caloriesKcal, 1800);
      expect(_suggest(activity: IntroActivity.active).caloriesKcal, 2300);
      expect(_suggest().waterMl, 2500);
      expect(_suggest().caloriesText, '2.050 kcal');
      expect(_suggest().waterText, '2,5 L');
      expect(_suggest(weight: 57).waterText, '2 L');
    });

    test('never suggests a deficit to an underweight person', () {
      final lose = _suggest(goal: IntroGoal.lose, weight: 50);
      expect(lose.note, contains('önermedik'));
      expect(lose.caloriesKcal, _suggest(weight: 50).caloriesKcal);
      expect(_suggest(goal: IntroGoal.lose).note, isNull);
      final floored = _suggest(
        goal: IntroGoal.lose,
        activity: IntroActivity.sitting,
        age: 70,
        height: 150,
        weight: 45,
      );
      expect(floored.caloriesKcal, 1200);
      expect(floored.note, contains('alt sınır'));
    });

    test('every allowed answer stays inside floors and API limits', () {
      for (final goal in IntroGoal.values) {
        for (final sex in IntroSex.values) {
          for (final activity in IntroActivity.values) {
            for (final age in [18, 120]) {
              for (final height in [100, 250]) {
                for (final weight in [25.0, 400.0]) {
                  final value = _suggest(
                    goal: goal,
                    sex: sex,
                    activity: activity,
                    age: age,
                    height: height,
                    weight: weight,
                  );
                  expect(value.caloriesKcal, inInclusiveRange(1200, 10000));
                  expect(value.waterMl, inInclusiveRange(1500, 3500));
                }
              }
            }
          }
        }
      }
    });
  });

  group('first login', () {
    test('saves targets and first measurement once, then erases', () async {
      final session = _Session();
      final at = DateTime.now().subtract(const Duration(hours: 2));
      await _store.write(_draft(at: at));
      // Two shells starting together share one run.
      final results = await Future.wait([
        StarterDraftSync(session).run(),
        StarterDraftSync(session).run(),
      ]);
      expect(results, everyElement(StarterDraftResult.saved));
      expect(session.writes, hasLength(2));
      expect(session.writes.first.$1, _targetsPath);
      expect(session.writes.first.$2, {
        'dailyCaloriesTargetKcal': 2100,
        'dailyWaterTargetMl': 2500,
      });
      expect(session.writes.last.$1, _measurementsPath);
      expect(session.writes.last.$2['weightKg'], 72.5);
      expect(
        session.writes.last.$2['measuredAt'],
        at.toUtc().toIso8601String(),
      );
      expect(await _store.read(), isNull);
      expect(await StarterDraftSync(session).run(), StarterDraftResult.nothing);
      expect(session.writes, hasLength(2));
    });

    test('a declined suggestion records only the weight', () async {
      final session = _Session();
      await _store.write(_draft(accepted: false));
      await StarterDraftSync(session).run();
      expect(session.writes.single.$1, _measurementsPath);
    });

    test('existing targets and measurements are never replaced', () async {
      final session = _Session()
        ..targets['dailyProteinTargetGrams'] = 90
        ..measurements.add(bodyJson());
      await _store.write(_draft());
      expect(await StarterDraftSync(session).run(), StarterDraftResult.nothing);
      expect(session.writes, isEmpty);
      expect(await _store.read(), isNull);
    });

    test('another account neither receives nor erases the draft', () async {
      final session = _Session();
      await _store.write(_draft(email: 'other@example.test'));
      expect(await StarterDraftSync(session).run(), StarterDraftResult.nothing);
      expect(session.writes, isEmpty);
      expect(await _store.read(), isNotNull);
    });

    test('an account change midway stops before the measurement', () async {
      final session = _Session();
      session.afterTargetWrite = session.changeOwner;
      await _store.write(_draft());
      await StarterDraftSync(session).run();
      expect(session.writes.single.$1, _targetsPath);
    });

    test('another account does not wait for a pending run', () async {
      final slow = _Session()..gate = Completer<void>();
      await _store.write(_draft());
      final pending = StarterDraftSync(slow).run();
      final other = _Session()..owner = waterClientId;
      expect(await StarterDraftSync(other).run(), StarterDraftResult.saved);
      expect(other.writes, hasLength(2));
      slow.end();
      slow.gate!.complete();
      expect(await pending, StarterDraftResult.nothing);
      expect(slow.writes, isEmpty);
    });

    test('a token renewal midway is reported for retry', () async {
      final session = _Session()..continuity = Object();
      session.afterTargetWrite = session.end;
      await _store.write(_draft());
      expect(await StarterDraftSync(session).run(), StarterDraftResult.failed);
      session.authenticated = true;
      expect(await StarterDraftSync(session).run(), StarterDraftResult.saved);
      expect(session.measurements, hasLength(1));
    });

    test('a failure keeps the draft and the retry does not repeat', () async {
      final session = _Session()..failMeasurement = true;
      await _store.write(_draft());
      expect(await StarterDraftSync(session).run(), StarterDraftResult.failed);
      expect(await _store.read(), isNotNull);
      session.failMeasurement = false;
      expect(await StarterDraftSync(session).run(), StarterDraftResult.saved);
      expect(session.writes.where((x) => x.$1 == _targetsPath), hasLength(1));
      expect(session.measurements, hasLength(1));
    });

    test('an expired draft is erased', () async {
      await _store.write(
        _draft(at: DateTime.now().subtract(const Duration(days: 31))),
      );
      expect(await _store.read(), isNull);
    });
  });

  for (final accept in [true, false]) {
    testWidgets('registration keeps the answers when accepted is $accept', (
      tester,
    ) async {
      await _register(tester, _RegistrationApi(), accept: accept);
      final draft = (await _store.read())!;
      expect(draft.email, 'synthetic@example.test');
      expect(draft.weightKg, 72.5);
      expect(draft.caloriesKcal, accept ? 2050 : null);
      expect(draft.waterMl, accept ? 2500 : null);
      expect(tester.takeException(), isNull);
    });
  }

  testWidgets('a lost registration reply still keeps the answers', (
    tester,
  ) async {
    await _register(
      tester,
      _RegistrationApi()..failure = const RegistrationApiException.connection(),
    );
    expect((await _store.read())?.caloriesKcal, 2050);
  });

  testWidgets('a rejected registration keeps nothing on the device', (
    tester,
  ) async {
    await _register(
      tester,
      _RegistrationApi()..failure = const RegistrationApiException('Hata'),
    );
    expect(await _store.read(), isNull);
  });

  testWidgets('a dietitian account keeps no introduction draft', (
    tester,
  ) async {
    await _register(tester, _RegistrationApi(), dietitian: true);
    expect(await _store.read(), isNull);
  });

  testWidgets('the shell saves the draft and tells the user', (tester) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = const Size(390, 844);
    addTearDown(tester.view.reset);
    final session = _ShellSession();
    addTearDown(session.dispose);
    await _store.write(_draft(email: 'mert-ali@example.test'));
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: const MaterialApp(home: MainShell()),
      ),
    );
    await tester.pumpAndSettle();
    expect(
      find.text('Başlangıç bilgilerin hesabına kaydedildi.'),
      findsOneWidget,
    );
    expect(session.patched, {
      'dailyCaloriesTargetKcal': 2100,
      'dailyWaterTargetMl': 2500,
    });
    // Günüm reloaded after the save instead of keeping the empty state.
    expect(find.textContaining('2.100 kcal'), findsOneWidget);
    expect(find.text('Henüz hedef belirlenmedi'), findsNothing);
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox.shrink());
  });
}

/// The Günüm fixture plus empty-account targets and measurements.
class _ShellSession extends DayTestSession {
  _ShellSession() {
    hasPlan = false;
  }
  final _starter = _Session();
  Map<String, Object?>? patched;

  @override
  Future<JsonApiResponse> authorizedRequest({
    required String path,
    Map<String, Object?>? payload,
    String? profileContext,
    String? method,
    int maxResponseBytes = 65536,
  }) {
    final route = Uri.parse(path).path;
    final ours = route == _targetsPath || route == _measurementsPath;
    if (route == _targetsPath && payload != null) patched = payload;
    return ours
        ? _starter.authorizedRequest(
            path: path,
            payload: payload,
            method: method,
          )
        : super.authorizedRequest(
            path: path,
            payload: payload,
            profileContext: profileContext,
            method: method,
            maxResponseBytes: maxResponseBytes,
          );
  }
}

Future<void> _register(
  WidgetTester tester,
  RegistrationApi api, {
  bool accept = true,
  bool dietitian = false,
}) async {
  tester.view.devicePixelRatio = 1;
  tester.view.physicalSize = const Size(390, 844);
  addTearDown(tester.view.reset);
  await tester.pumpWidget(
    MaterialApp(
      home: OnboardingPage(onLogin: () {}, registrationApi: api),
    ),
  );
  Future<void> tap(Finder finder) async {
    await tester.ensureVisible(finder);
    await tester.pumpAndSettle();
    await tester.tap(finder);
    await tester.pumpAndSettle();
  }

  Finder key(String name) => find.byKey(ValueKey('onboarding-$name'));
  await tester.pumpAndSettle();
  if (dietitian) {
    await tap(key('dietitian'));
    await tap(key('dietitian-account'));
  } else {
    await tap(key('start'));
    await tap(key('goal-next'));
    await tester.enterText(key('age'), '28');
    await tester.enterText(key('height'), '170');
    await tester.enterText(key('weight'), '72,5');
    await tap(key('sex-female'));
    await tap(key('review'));
    await tap(key(accept ? 'account' : 'skip-suggestion'));
  }
  expect(find.byType(RegisterPage), findsOneWidget);
  final fields = find.byType(TextFormField);
  await tester.enterText(fields.at(0), 'Sentetik Kişi');
  await tester.enterText(fields.at(1), 'synthetic@example.test');
  await tester.enterText(fields.at(2), 'Sentetik şifre');
  await tap(find.widgetWithText(FilledButton, 'Hesabımı oluştur'));
  // Leaves the verification page's cooldown timer behind.
  await tester.pumpWidget(const SizedBox.shrink());
}
