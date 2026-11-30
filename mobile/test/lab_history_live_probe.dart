// Opt-in Android test with a disposable M13 HTTPS API/PostgreSQL. PDF rendering
// and HTTP are real; the picker handoff and exact-fixture scanner are synthetic.
import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:flutter/foundation.dart' show debugPrintSynchronously;
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/auth/refresh_token_store.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_viewer_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_history_controller.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_history_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_sheet.dart';
import 'lab_report_test_support.dart' show LabPickerFake;

class _LiveApi extends LabReportsApi {
  _LiveApi(super.session);
  LabReportSummaryResponse? uploaded;
  @override
  Future<LabReportSummaryResponse> upload(upload) async =>
      uploaded = await super.upload(upload);
}

Future<void> main() async {
  final binding = WidgetsFlutterBinding.ensureInitialized();
  final driver = LiveWidgetController(binding);
  final session = AuthSession(store: _ProbeStore());
  final errors = <String>[];
  var stage = 'startup';
  FlutterError.onError = (details) =>
      errors.add(details.exception.runtimeType.toString());
  void check(bool ok, String code) {
    if (!ok) throw StateError(code);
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
    for (var i = 0; i < 25 && target.evaluate().isEmpty; i++) {
      await driver.drag(scroll, const Offset(0, -220));
      await driver.pumpAndSettle();
    }
    check(target.evaluate().length == 1, 'visible_control');
    await driver.ensureVisible(target);
    await driver.pumpAndSettle();
  }

  try {
    check(
      const bool.fromEnvironment('M13_ISOLATED_PROBE') &&
          LabConsentPolicy.syntheticTestsEnabled,
      'isolated_opt_in',
    );
    await session.initialize();
    check(
      await session.signIn(
        email: 'm13-e2e@example.test',
        password: 'SyntheticM13!pass987',
      ),
      'login',
    );
    final api = _LiveApi(session), dietitians = DietitianApi(session);
    final history = LabHistoryController(api, dietitians);
    check((await api.list()).totalCount == 0, 'empty_account');
    final original = base64Decode(
      const String.fromEnvironment('M13_PDF_BASE64'),
    );
    final selected = await LabDocumentPicker().validate(
      original,
      expectPdf: true,
    );
    runApp(
      AuthSessionScope(
        session: session,
        child: MaterialApp(
          theme: AppTheme.light,
          home: LabReportHistoryPage(
            controller: history,
            picker: LabPickerFake()..next = selected,
          ),
        ),
      ),
    );
    await until(() => history.ready && !history.loading, 'history_loaded');
    await driver.tap(find.text('Yeni belge yükle'));
    await driver.pumpAndSettle();
    await see(find.text('PDF seç'));
    await driver.tap(find.text('PDF seç'));
    await driver.pumpAndSettle();
    await see(find.text('Belgeyi yükle'));
    await driver.tap(find.text('Belgeyi yükle'));
    await until(() => api.uploaded != null, 'upload_201');
    await see(find.text('Belge geçmişine dön'));
    await driver.tap(find.text('Belge geçmişine dön'));
    await until(() => history.ready && !history.loading, 'upload_refresh');
    check(
      history.rows.length == 1 && history.rows.single.processingStatus == null,
      'history_metadata',
    );
    final id = history.rows.single.id;
    check(history.rows.single.document?.status == 'quarantined', 'quarantine');
    check(
      (await api.consents(history.relationship!.id)).isEmpty,
      'no_auto_consent',
    );
    stage = 'scan';
    debugPrintSynchronously(
      'M13_QUARANTINE_VERIFIED ${const String.fromEnvironment('M13_RUN_ID')}',
    );
    for (
      var i = 0;
      i < 90 && (await api.get(id)).document?.status != 'clean';
      i++
    ) {
      await Future<void>.delayed(const Duration(seconds: 1));
    }
    await history.load();
    await driver.pumpAndSettle();
    check(history.rows.single.document?.status == 'clean', 'fixture_scan');
    stage = 'original';
    await see(find.text('Orijinal belgeyi aç'));
    await driver.tap(find.text('Orijinal belgeyi aç'));
    await until(
      () =>
          find.byType(Image).evaluate().length == 1 &&
          find.byType(LinearProgressIndicator).evaluate().isEmpty,
      'original_rendered',
    );
    check(
      find.byType(LabDocumentViewerPage).evaluate().length == 1,
      'in_app_viewer',
    );
    await driver.tap(find.byTooltip('Back'));
    await driver.pumpAndSettle();
    await until(() => history.ready && !history.loading, 'viewer_return');
    stage = 'share';
    await see(find.text('Paylaşımı yönet'));
    await driver.tap(find.text('Paylaşımı yönet'));
    await driver.pumpAndSettle();
    await see(find.text('Aktif diyetisyen bağlantısı'));
    await driver.tap(find.text('Aktif diyetisyen bağlantısı'));
    await driver.pumpAndSettle();
    final sharing = driver
        .widget<LabSharingSheet>(find.byType(LabSharingSheet))
        .controller;
    await until(() => sharing.ready && !sharing.busy, 'sharing_loaded');
    sharing.reviewPolicy(true);
    await sharing.createConsent();
    check(
      sharing.consent != null && sharing.permission?.isGranted != true,
      'consent_separate',
    );
    await sharing.grantPermission();
    check(sharing.share?.granted == false, 'category_separate');
    sharing.reviewDocument(true);
    await sharing.setDocumentSharing(true);
    check(
      (await api.sharing(id, sharing.relationship.id)).granted,
      'share_true',
    );
    stage = 'ended';
    await dietitians.endRelationship(sharing.relationship);
    await sharing.load();
    check(
      !sharing.activeRelationship &&
          sharing.share?.granted == true &&
          sharing.accessLabel.contains('kapalı'),
      'ended_access_closed',
    );
    await sharing.setDocumentSharing(false);
    await sharing.withdrawConsent();
    check(
      !(await api.sharing(id, sharing.relationship.id)).granted,
      'ended_revoke',
    );
    await see(find.text('Kapat'));
    await driver.tap(find.text('Kapat'));
    await driver.pumpAndSettle();
    await until(() => history.ready && !history.loading, 'sharing_return');
    check(
      history.relationship == null &&
          history.sharingLabel(history.rows.single).contains('kapalı'),
      'history_access_refreshed',
    );
    stage = 'foreign';
    final foreign = AuthSession(store: _ProbeStore());
    await foreign.initialize();
    check(
      await foreign.signIn(
        email: 'm13-other@example.test',
        password: 'SyntheticM13!pass987',
      ),
      'foreign_login',
    );
    for (final action in [
      () => LabReportsApi(foreign).get(id),
      () => LabReportsApi(foreign).delete(id),
    ]) {
      try {
        await action();
        throw StateError('foreign_access');
      } on LabApiException catch (e) {
        check(e.status == 404, 'foreign_404');
      }
    }
    foreign.dispose();
    stage = 'delete';
    await see(find.text('Belgeyi sil'));
    await driver.tap(find.text('Belgeyi sil'));
    await driver.pumpAndSettle();
    await driver.tap(find.widgetWithText(FilledButton, 'Belgeyi sil').last);
    await until(
      () =>
          history.ready &&
          !history.loading &&
          history.deleting == null &&
          history.rows.isEmpty,
      'delete_204',
    );
    check((await api.list()).totalCount == 0, 'deleted_list');
    check(errors.isEmpty, 'flutter_errors');
    debugPrintSynchronously(
      'M13_E2E_RESULT {"ok":true,"upload":201,"historyRefresh":true,"originalPdf":true,"sharing":true,"endedRevocation":true,"foreignReadDelete":404,"delete":204,"scanner":"synthetic-fixture-only","picker":"synthetic-handoff"}',
    );
  } catch (e) {
    debugPrintSynchronously(
      'M13_E2E_RESULT ${jsonEncode({'ok': false, 'stage': stage, 'code': e is StateError ? e.message : e.runtimeType.toString()})}',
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
