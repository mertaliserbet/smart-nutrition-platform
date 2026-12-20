import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../../core/network/api_config.dart';
import '../auth/auth_session.dart';
import '../body_measurements/body_measurement_api.dart';
import '../personal_nutrition_targets/personal_nutrition_target_api.dart';

/// Answers waiting for the new account's first verified login.
class StarterDraft {
  const StarterDraft({
    required this.email,
    required this.weightKg,
    required this.recordedAt,
    this.caloriesKcal,
    this.waterMl,
  });

  final String email;
  final double weightKg;
  final DateTime recordedAt;

  /// Null unless the user accepted the suggestion.
  final int? caloriesKcal, waterMl;
}

/// Encrypted on the device, because registration does not open a session and the
/// app may be closed while the user looks for the verification e-mail.
class StarterDraftStore {
  const StarterDraftStore();
  static const _storage = FlutterSecureStorage(
    aOptions: AndroidOptions(
      resetOnError: false,
      migrateOnAlgorithmChange: false,
    ),
    iOptions: IOSOptions(
      accessibility: KeychainAccessibility.unlocked_this_device,
      synchronizable: false,
    ),
  );
  static const lifetime = Duration(days: 30);
  static String get _key =>
      'smart_nutrition.starter.v1.${base64UrlEncode(utf8.encode(ApiConfig.baseUri.origin))}';

  Future<void> write(StarterDraft draft) => _storage.write(
    key: _key,
    value: jsonEncode({
      'email': draft.email,
      'weightKg': draft.weightKg,
      'recordedAt': draft.recordedAt.toUtc().toIso8601String(),
      'caloriesKcal': draft.caloriesKcal,
      'waterMl': draft.waterMl,
    }),
  );

  /// Unreadable or expired drafts are erased instead of being kept around.
  Future<StarterDraft?> read() async {
    final value = await _storage.read(key: _key);
    if (value == null) return null;
    try {
      final body = jsonDecode(value) as Map<String, dynamic>;
      final draft = StarterDraft(
        email: body['email'] as String,
        weightKg: (body['weightKg'] as num).toDouble(),
        recordedAt: DateTime.parse(body['recordedAt'] as String),
        caloriesKcal: body['caloriesKcal'] as int?,
        waterMl: body['waterMl'] as int?,
      );
      if (DateTime.now().difference(draft.recordedAt) < lifetime) return draft;
    } on FormatException {
      // Erased below.
    } on TypeError {
      // Erased below.
    }
    await clear();
    return null;
  }

  Future<void> clear() => _storage.delete(key: _key);
}

enum StarterDraftResult { nothing, saved, failed }

/// Moves the draft into the signed-in account through the existing endpoints.
class StarterDraftSync {
  StarterDraftSync(
    this.session, {
    this.store = const StarterDraftStore(),
    PersonalNutritionTargetApi? targets,
    BodyMeasurementApi? measurements,
  }) : _targets = targets ?? PersonalNutritionTargetApi(session),
       _measurements = measurements ?? BodyMeasurementApi(session);

  final AuthSession session;
  final StarterDraftStore store;
  final PersonalNutritionTargetApi _targets;
  final BodyMeasurementApi _measurements;
  static final _running = <String, Future<StarterDraftResult>>{};

  /// Shared, so two open shells can never record the same weight twice.
  Future<StarterDraftResult> run() {
    final owner = session.user?.id;
    if (owner == null) return Future.value(StarterDraftResult.nothing);
    return _running[owner] ??= _run().whenComplete(() {
      _running.remove(owner);
    });
  }

  Future<StarterDraftResult> _run() async {
    final StarterDraft? draft;
    final user = session.user;
    final continuity = session.accountContinuity;
    if (user == null || user.role != 'client') {
      return StarterDraftResult.nothing;
    }
    try {
      draft = await store.read();
    } catch (_) {
      return StarterDraftResult.nothing;
    }
    if (draft == null ||
        draft.email.toLowerCase() != user.email.toLowerCase()) {
      return StarterDraftResult.nothing;
    }
    // user is briefly null while the same verified account renews its token.
    bool sameAccount() =>
        session.user?.id == user.id ||
        session.user == null &&
            continuity != null &&
            identical(session.accountContinuity, continuity);
    var saved = false;
    try {
      // Existing records win. The checks also make a retry after a lost
      // response safe: nothing is overwritten or recorded twice.
      if (draft.caloriesKcal != null || draft.waterMl != null) {
        final current = await _targets.get();
        if (!sameAccount()) return StarterDraftResult.nothing;
        if (current.values.values.every((value) => value == null)) {
          await _targets.patch({
            if (draft.caloriesKcal != null)
              'dailyCaloriesTargetKcal': draft.caloriesKcal,
            if (draft.waterMl != null) 'dailyWaterTargetMl': draft.waterMl,
          });
          saved = true;
        }
      }
      if (!sameAccount()) return StarterDraftResult.nothing;
      final existing = await _measurements.list(pageSize: 1);
      if (!sameAccount()) return StarterDraftResult.nothing;
      if (existing.totalCount == 0) {
        await _measurements.create(
          values: {'weightKg': draft.weightKg},
          measuredAt: draft.recordedAt,
        );
        saved = true;
      }
      await store.clear();
      return saved ? StarterDraftResult.saved : StarterDraftResult.nothing;
    } catch (_) {
      return sameAccount()
          ? StarterDraftResult.failed
          : StarterDraftResult.nothing;
    }
  }
}
