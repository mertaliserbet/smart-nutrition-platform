// Opt-in emulator probe for a dedicated disposable M12 API/database.
// Native PDF rendering is real; picker handoff is synthetic. This does not
// exercise Android permission dialogs, physical camera hardware or a real scanner.
import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:flutter/foundation.dart' show debugPrintSynchronously;
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_sheet.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_upload_controller.dart';
import 'lab_report_test_support.dart' show LabPickerFake, labPng;

Future<void> main() async {
  final binding = WidgetsFlutterBinding.ensureInitialized();
  final driver = LiveWidgetController(binding);
  final session = AuthSession(store: _ProbeStore());
  final errors = <String>[];
  const runId = String.fromEnvironment('M12_RUN_ID');
  var stage = 'startup';
  FlutterError.onError = (details) {
    errors.add(details.exception.runtimeType.toString());
  };
  void check(bool condition, String code) {
    if (!condition) throw StateError(code);
  }

  Future<void> until(bool Function() ready, String code) async {
    for (var i = 0; i < 90 && !ready(); i++) {
      await driver.pump(const Duration(milliseconds: 200));
      await Future<void>.delayed(const Duration(milliseconds: 100));
    }
    check(ready(), code);
    await driver.pumpAndSettle();
  }

  Future<void> see(Finder target) async {
    final scroll = find.byType(Scrollable).last;
    for (var i = 0; i < 30 && target.evaluate().isEmpty; i++) {
      await driver.drag(scroll, const Offset(0, -220));
      await driver.pumpAndSettle();
    }
    check(target.evaluate().length == 1, 'visible_control');
    await driver.ensureVisible(target);
    await driver.pumpAndSettle();
  }

  try {
    check(
      const bool.fromEnvironment('M12_ISOLATED_PROBE') &&
          LabConsentPolicy.syntheticTestsEnabled,
      'isolated_probe_opt_in_required',
    );
    await session.initialize();
    check(
      await session.signIn(
        email: 'm12-e2e@example.test',
        password: 'SyntheticM12!pass987',
      ),
      'login',
    );
    final picker = LabPickerFake();
    final native = LabDocumentPicker();
    final pdf = base64Decode(const String.fromEnvironment('M12_PDF_BASE64'));
    final selected = await native.validate(pdf, expectPdf: true);
    check(selected.pages == 1 && selected.preview.isNotEmpty, 'native_pdf');
    final image = await native.validate(labPng());
    check(image.mediaType == 'image/png', 'native_image');
    final api = LabReportsApi(session);
    final dietitians = DietitianApi(session);
    final flow = LabUploadController(api, dietitians);
    picker.next = selected;
    runApp(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          theme: AppTheme.light,
          home: LabReportsPage(controller: flow, picker: picker),
        ),
      ),
    );
    await until(() => flow.ready, 'relationship');
    await see(find.text('PDF seç'));
    await driver.tap(find.text('PDF seç'));
    await driver.pumpAndSettle();
    check(flow.document != null && flow.uploaded == null, 'local_preview');
    await see(find.text('Belgeyi yükle'));
    await driver.tap(find.text('Belgeyi yükle'));
    await until(() => !flow.uploading, 'upload_finished');
    check(flow.uploaded != null && flow.error == null, 'upload_201');
    final reportId = flow.uploaded!.id;
    final relation = flow.relationship!;
    check((await api.consents(relation.id)).isEmpty, 'upload_no_consent');
    check(
      (await dietitians.permissions(
        relation.id,
      )).every((p) => p.category != 'lab_reports' || !p.isGranted),
      'upload_no_category',
    );
    check(
      !(await api.sharing(reportId, relation.id)).granted,
      'upload_no_share',
    );
    await see(find.text('Bu belgenin paylaşımını seç'));
    await driver.tap(find.text('Bu belgenin paylaşımını seç'));
    await driver.pumpAndSettle();
    final share = driver
        .widget<LabSharingSheet>(find.byType(LabSharingSheet))
        .controller;
    await until(() => share.ready && !share.busy, 'sharing_loaded');
    check(
      !share.canShare && share.report?.document?.status == 'quarantined',
      'quarantine',
    );
    debugPrintSynchronously('M12_QUARANTINE_VERIFIED $runId');
    stage = 'consent';
    await see(find.byType(CheckboxListTile).first);
    await driver.tap(find.byType(CheckboxListTile).first);
    await see(find.text('Test açık onayını kaydet'));
    await driver.tap(find.text('Test açık onayını kaydet'));
    await until(() => !share.busy, 'consent_finished');
    check(
      share.consent != null && share.permission?.isGranted != true,
      'consent_only',
    );
    stage = 'category';
    await see(find.text('Tahlil kategorisine izin ver'));
    await driver.tap(find.text('Tahlil kategorisine izin ver'));
    await driver.pumpAndSettle();
    await driver.tap(
      find.widgetWithText(FilledButton, 'Tahlil kategorisine izin ver').last,
    );
    await until(() => !share.busy, 'category_finished');
    check(
      share.permission?.isGranted == true && share.share?.granted == false,
      'category_only',
    );
    stage = 'scan';
    // The host performs an exact-fixture-only scan after the quarantine marker.
    for (var i = 0; i < 60 && share.report?.document?.status != 'clean'; i++) {
      await Future<void>.delayed(const Duration(seconds: 1));
      await share.load();
    }
    check(share.report?.document?.status == 'clean', 'fixture_scan');
    stage = 'report_share';
    await driver.pumpAndSettle();
    await see(find.byType(CheckboxListTile).last);
    await driver.tap(find.byType(CheckboxListTile).last);
    await driver.pumpAndSettle();
    await see(find.text('Bu belgeyi paylaş'));
    await driver.tap(find.text('Bu belgeyi paylaş'));
    await until(() => !share.busy, 'sharing_finished');
    check(
      (await api.sharing(reportId, relation.id)).granted,
      'explicit_report_share',
    );
    final foreign = AuthSession(store: _ProbeStore());
    await foreign.initialize();
    check(
      await foreign.signIn(
        email: 'm12-other@example.test',
        password: 'SyntheticM12!pass987',
      ),
      'foreign_login',
    );
    try {
      await LabReportsApi(foreign).get(reportId);
      throw StateError('foreign_report_visible');
    } on LabApiException catch (e) {
      check(e.status == 404, 'foreign_404');
    } finally {
      foreign.dispose();
    }
    await share.setDocumentSharing(false);
    check(!(await api.sharing(reportId, relation.id)).granted, 'report_revoke');
    await share.withdrawConsent();
    check(
      (await api.consents(relation.id)).every((c) => !c.active),
      'consent_withdraw',
    );
    check(
      (await dietitians.permissions(
        relation.id,
      )).where((p) => p.category == 'lab_reports').every((p) => !p.isGranted),
      'category_cascade',
    );
    check(errors.isEmpty, 'flutter_errors');
    debugPrintSynchronously(
      'M12_E2E_RESULT {"ok":true,"nativePdf":true,"nativeImage":true,"upload":201,"independentConsent":true,"explicitShare":true,"revocation":true,"foreign":404,"scanner":"synthetic-fixture-only","picker":"synthetic-handoff"}',
    );
  } catch (e) {
    final safe = e is StateError ? e.message : e.runtimeType.toString();
    debugPrintSynchronously(
      'M12_E2E_RESULT ${jsonEncode({'ok': false, 'code': safe, 'stage': stage})}',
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
  Future<void> write(StoredRefreshToken token) async {
    value = token;
  }

  @override
  Future<void> clear() async {
    value = null;
  }
}
