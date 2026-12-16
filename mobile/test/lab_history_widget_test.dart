import 'dart:async';
import 'dart:typed_data';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/document_download.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_viewer_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_history_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_relationship_sheet.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_sheet.dart';
import 'lab_history_test_support.dart';
import 'lab_report_test_support.dart';

class _PreviewReader extends LabDocumentPicker {
  _PreviewReader() : super(pdf: LabPdfFake());
  bool corrupt = false;
  @override
  Future<LabSelectedDocument> validate(
    Uint8List bytes, {
    String name = 'Belge',
    bool expectPdf = false,
  }) async {
    if (corrupt) throw const LabDocumentException('Belge bozuk.');
    return LabSelectedDocument(
      bytes: bytes,
      name: name,
      mediaType: 'image/png',
      pages: 1,
      preview: labPng(),
    );
  }
}

void main() {
  late LabSession session;
  late HistoryDietitians dietitians;
  late HistoryApi api;
  setUp(() {
    session = LabSession();
    dietitians = HistoryDietitians(session);
    api = HistoryApi(session, dietitians);
    // Most tests start with sharing already enabled, so the first-visit prompt stays closed.
    dietitians.rows = [
      DietitianApi.parsePermission(labPermission(granted: true)),
    ];
    api.records = [ConsentRecordResponse(labConsent())];
  });
  tearDown(() => session.dispose());
  Future<void> see(
    WidgetTester tester,
    Finder target, {
    double delta = 220,
  }) async {
    await tester.scrollUntilVisible(
      target,
      delta,
      scrollable: find.byType(Scrollable).first,
    );
    await tester.pumpAndSettle();
  }

  for (final dark in [false, true]) {
    testWidgets(
      'document history $dark fits narrow large text, pages and confirms delete',
      (tester) async {
        tester.view.physicalSize = const Size(340, 850);
        tester.view.devicePixelRatio = 1;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);
        api.total = 11;
        api.reports = [historyReport(processing: 'processing')];
        api.sourcePages[2] = [
          historyReport(id: labDocId, processing: 'processing'),
        ];
        await tester.pumpWidget(
          MaterialApp(
            theme: dark ? ThemeData.dark() : ThemeData.light(),
            builder: (context, child) => MediaQuery(
              data: MediaQuery.of(
                context,
              ).copyWith(textScaler: const TextScaler.linear(1.5)),
              child: child!,
            ),
            home: LabReportHistoryPage(api: api, dietitianApi: dietitians),
          ),
        );
        await tester.pumpAndSettle();
        await see(tester, find.text('Daha fazla belge ara'));
        expect(find.text('İşlem sürüyor'), findsOneWidget);
        await tester.tap(find.text('Daha fazla belge ara'));
        await tester.pumpAndSettle();
        expect(api.pages, [1, 2]);
        await see(tester, find.text('Belgeyi sil').first, delta: -220);
        await tester.tap(find.text('Belgeyi sil').first);
        await tester.pumpAndSettle();
        expect(api.deletes, 0);
        await tester.tap(find.widgetWithText(FilledButton, 'Belgeyi sil').last);
        await tester.pumpAndSettle();
        expect(api.deletes, 1);
        await see(tester, find.text('Henüz yüklenmiş belge yok.'), delta: -220);
        expect(tester.takeException(), isNull);
        await tester.pumpWidget(const SizedBox());
      },
    );
  }
  testWidgets('consent management can open during a pending history request', (
    tester,
  ) async {
    final pending =
        Completer<({List<LabReportSummaryResponse> items, int totalCount})>();
    api.pendingList = pending.future;
    await tester.pumpWidget(
      MaterialApp(
        home: LabReportHistoryPage(api: api, dietitianApi: dietitians),
      ),
    );
    await tester.tap(find.text('Onay ver'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Aktif diyetisyen bağlantısı'));
    await tester.pumpAndSettle();
    expect(find.byType(LabSharingSheet), findsOneWidget);
    expect(api.consentReads, 1);
    pending.complete((items: <LabReportSummaryResponse>[], totalCount: 0));
    await tester.pumpWidget(const SizedBox());
  });

  testWidgets(
    'first visit without consent asks once; one action enables sharing',
    (tester) async {
      dietitians.rows = [];
      api.records = [];
      await tester.pumpWidget(
        MaterialApp(
          home: LabReportHistoryPage(api: api, dietitianApi: dietitians),
        ),
      );
      await tester.pumpAndSettle();
      expect(find.byType(LabSharingSheet), findsOneWidget);
      expect(find.text('Onayla ve paylaş'), findsOneWidget);
      final enable = find.widgetWithText(FilledButton, 'Onayla ve paylaş');
      expect(tester.widget<FilledButton>(enable).onPressed, isNull);
      await tester.tap(find.byType(CheckboxListTile));
      await tester.pumpAndSettle();
      await tester.tap(enable);
      await tester.pumpAndSettle();
      expect(api.consentCreates, 1);
      expect(api.grants, 1);
      expect(api.shareWrites, 0);
      expect(find.text('Paylaşımı durdur'), findsOneWidget);
      await tester.tap(find.text('Kapat'));
      await tester.pumpAndSettle();
      expect(find.byType(LabSharingSheet), findsNothing);
      expect(
        find.text('Tahlillerin diyetisyeninle paylaşılıyor'),
        findsOneWidget,
      );
      await tester.pumpWidget(const SizedBox());
    },
  );

  testWidgets(
    'declining the first-visit prompt does not reopen it on refresh',
    (tester) async {
      dietitians.rows = [];
      api.records = [];
      await tester.pumpWidget(
        MaterialApp(
          home: LabReportHistoryPage(api: api, dietitianApi: dietitians),
        ),
      );
      await tester.pumpAndSettle();
      await tester.tap(find.text('Kapat'));
      await tester.pumpAndSettle();
      expect(find.text('Tahlil paylaşımı kapalı'), findsOneWidget);
      await tester.tap(find.text('Belge listesini yenile'));
      await tester.pumpAndSettle();
      expect(find.byType(LabSharingSheet), findsNothing);
      expect(api.consentCreates, 0);
      await tester.pumpWidget(const SizedBox());
    },
  );

  testWidgets('history loading, error retry, empty state and account switch', (
    tester,
  ) async {
    final pending =
        Completer<({List<LabReportSummaryResponse> items, int totalCount})>();
    api.pendingList = pending.future;
    await tester.pumpWidget(
      MaterialApp(
        home: LabReportHistoryPage(api: api, dietitianApi: dietitians),
      ),
    );
    await tester.pump();
    expect(find.byType(LinearProgressIndicator), findsOneWidget);
    pending.completeError(StateError('private-body'));
    await tester.pumpAndSettle();
    expect(
      find.text('Belge geçmişi yüklenemedi. Yeniden deneyin.'),
      findsOneWidget,
    );
    expect(find.textContaining('private-body'), findsNothing);
    api.pendingList = null;
    api.reports = [];
    api.total = 0;
    await tester.tap(find.text('Belge listesini yenile'));
    await tester.pumpAndSettle();
    expect(find.text('Henüz yüklenmiş belge yok.'), findsOneWidget);
    session.changeOwner();
    await tester.pumpAndSettle();
    expect(find.textContaining('Belge geçmişi gizlendi'), findsOneWidget);
    expect(find.text('Henüz yüklenmiş belge yok.'), findsNothing);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('upload returns to history and refreshes without another POST', (
    tester,
  ) async {
    await tester.pumpWidget(
      MaterialApp(
        home: LabReportHistoryPage(
          api: api,
          dietitianApi: dietitians,
          picker: LabPickerFake(),
        ),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.text('Yeni belge yükle'));
    await tester.pumpAndSettle();
    expect(find.byType(LabReportsPage), findsOneWidget);
    await tester.pageBack();
    await tester.pumpAndSettle();
    expect(api.lists, 2);
    expect(api.uploads, 0);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets(
    'uncertain upload returns for manual comparison, no automatic retry',
    (tester) async {
      await tester.pumpWidget(
        MaterialApp(
          home: LabReportHistoryPage(
            api: api,
            dietitianApi: dietitians,
            picker: LabPickerFake()..next = selectedLab(),
          ),
        ),
      );
      await tester.pumpAndSettle();
      await tester.tap(find.text('Yeni belge yükle'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('PDF seç'));
      await tester.pumpAndSettle();
      api.failure = const LabApiException('lost', uncertain: true);
      await see(tester, find.text('Belgeyi yükle'));
      await tester.tap(find.text('Belgeyi yükle'));
      await tester.pumpAndSettle();
      await see(tester, find.text('Belge geçmişini kontrol et'));
      await tester.tap(find.text('Belge geçmişini kontrol et'));
      await tester.pumpAndSettle();
      expect(
        find.textContaining('Önceki yüklemenin yanıtı alınamadı'),
        findsOneWidget,
      );
      expect(api.uploads, 1);
      expect(api.lists, 2);
      expect(
        tester
            .widget<FilledButton>(
              find.widgetWithText(FilledButton, 'Yeni belge yükle'),
            )
            .onPressed,
        isNull,
      );
      await tester.pumpWidget(const SizedBox());
    },
  );
  testWidgets(
    'viewer uses fresh metadata, no download in quarantine, retry, background and owner cleanup',
    (tester) async {
      api.current = historyReport(status: 'quarantined');
      await tester.pumpWidget(
        MaterialApp(
          home: LabDocumentViewerPage(
            api: api,
            reportId: labId,
            reader: _PreviewReader(),
          ),
        ),
      );
      await tester.pumpAndSettle();
      expect(api.downloads, 0);
      expect(find.byType(Image), findsNothing);
      api.current = historyReport();
      await tester.tap(find.text('Belgeyi yeniden aç'));
      await tester.pumpAndSettle();
      expect(api.downloads, 1);
      expect(find.byType(Image), findsOneWidget);
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      await tester.pumpAndSettle();
      expect(find.byType(Image), findsNothing);
      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await tester.pumpAndSettle();
      expect(api.downloads, 1);
      expect(find.byType(Image), findsNothing);
      await tester.tap(find.text('Belgeyi yeniden aç'));
      await tester.pumpAndSettle();
      expect(api.downloads, 2);
      session.changeOwner();
      await tester.pumpAndSettle();
      expect(find.byType(Image), findsNothing);
      await tester.pumpWidget(const SizedBox());
    },
  );
  testWidgets('late download cannot repopulate a changed account', (
    tester,
  ) async {
    final pending = Completer<DownloadedDocument>();
    api.pendingDownload = pending.future;
    await tester.pumpWidget(
      MaterialApp(
        home: LabDocumentViewerPage(
          api: api,
          reportId: labId,
          reader: _PreviewReader(),
        ),
      ),
    );
    await tester.pump();
    expect(api.downloads, 1);
    session.changeOwner();
    pending.complete(DownloadedDocument(labPng(), 'image/png'));
    await tester.pumpAndSettle();
    expect(find.byType(Image), findsNothing);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets('corrupt original stays closed with a safe retry message', (
    tester,
  ) async {
    await tester.pumpWidget(
      MaterialApp(
        home: LabDocumentViewerPage(
          api: api,
          reportId: labId,
          reader: _PreviewReader()..corrupt = true,
        ),
      ),
    );
    await tester.pumpAndSettle();
    expect(find.text('Belge bozuk.'), findsOneWidget);
    expect(find.byType(Image), findsNothing);
    await tester.pumpWidget(const SizedBox());
  });
  testWidgets(
    'ended relationship can be selected for report-specific revocation',
    (tester) async {
      dietitians.active = false;
      dietitians.ended = [
        const RelationshipResponse(
          id: labRelationId,
          clientId: labProfileId,
          dietitianId: labExpertId,
          status: 'ended',
        ),
      ];
      dietitians.endedTotal = 1;
      await tester.pumpWidget(
        MaterialApp(
          home: Scaffold(body: LabRelationshipSheet(api: dietitians)),
        ),
      );
      await tester.pumpAndSettle();
      expect(find.text('Sona ermiş bağlantı 1'), findsOneWidget);
      expect(find.textContaining('Erişim kapalı'), findsOneWidget);
      session.changeOwner();
      await tester.pumpAndSettle();
      expect(find.text('Sona ermiş bağlantı 1'), findsNothing);
      await tester.pumpWidget(const SizedBox());
    },
  );
}
