import 'dart:async';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_history_controller.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_controller.dart';
import 'lab_history_test_support.dart';
import 'lab_report_test_support.dart';

void main() {
  late LabSession session;
  late HistoryDietitians dietitians;
  late HistoryApi api;
  late LabHistoryController controller;
  setUp(() {
    session = LabSession();
    dietitians = HistoryDietitians(session);
    api = HistoryApi(session, dietitians);
    controller = LabHistoryController(api, dietitians);
  });
  tearDown(() {
    controller.dispose();
    session.dispose();
  });
  test(
    'manual-only pages are scanned and do not inflate the visible document count',
    () async {
      api.total = 21;
      api.sourcePages[1] = [historyReport(manual: true)];
      api.sourcePages[2] = [historyReport(manual: true)];
      api.sourcePages[3] = [historyReport()];
      await controller.load();
      expect(controller.rows.single.id, labId);
      expect(controller.rows.length, 1);
      expect(controller.hasMore, isFalse);
      expect(api.pages, [1, 2, 3]);
      expect(api.uploads, 0);
      expect(api.downloads, 0);
    },
  );
  test('empty, failure and explicit retry do not fabricate data', () async {
    api.reports = [];
    api.total = 0;
    await controller.load();
    expect(controller.ready, isTrue);
    api.listFails = true;
    await controller.load();
    expect(controller.ready, isFalse);
    expect(controller.rows, isEmpty);
    api.listFails = false;
    await controller.load();
    expect(controller.error, isNull);
    expect(api.lists, 3);
  });
  test(
    'a bounded manual-only scan remains incomplete until later documents are searched',
    () async {
      api.total = 41;
      for (var page = 1; page < 5; page++) {
        api.sourcePages[page] = [historyReport(manual: true)];
      }
      api.sourcePages[5] = [historyReport()];
      await controller.load();
      expect(controller.rows, isEmpty);
      expect(controller.hasMore, isTrue);
      expect(api.pages, [1, 2, 3]);
      await controller.loadMore();
      expect(controller.rows.length, 1);
      expect(controller.hasMore, isFalse);
      expect(api.pages, [1, 2, 3, 4, 5]);
    },
  );
  test(
    'manual-only complete history has no documents and no invented total',
    () async {
      api.total = 11;
      api.reports = [historyReport(manual: true)];
      await controller.load();
      expect(controller.rows, isEmpty);
      expect(controller.hasMore, isFalse);
      expect(api.pages, [1, 2]);
    },
  );
  test(
    'changed totals or overlapping pages are rejected instead of combining stale snapshots',
    () async {
      api.total = 11;
      await controller.load();
      api.total = 12;
      await controller.loadMore();
      expect(controller.ready, isFalse);
      expect(controller.rows, isEmpty);
      expect(controller.error, contains('Liste değişti'));
      api.total = 11;
      await controller.load();
      await controller.loadMore();
      expect(controller.ready, isFalse);
      expect(controller.rows, isEmpty);
      expect(controller.error, contains('Liste değişti'));
    },
  );
  test('upload review never resends or guesses matching content', () async {
    controller.reviewUpload = true;
    await controller.load();
    await controller.load();
    expect(controller.reviewUpload, isTrue);
    expect(api.uploads, 0);
  });
  test('one consent covers each report until it is withdrawn', () async {
    dietitians.rows = [
      DietitianApi.parsePermission(labPermission(granted: true)),
    ];
    api.records = [ConsentRecordResponse(labConsent())];
    api.sharingState = LabReportShareResponse(labShare(granted: true));
    await controller.load();
    expect(
      controller.sharingLabel(controller.rows.single),
      contains('paylaşılıyor'),
    );
    api.sharingState = LabReportShareResponse(labShare(granted: false));
    await controller.load();
    expect(
      controller.sharingLabel(controller.rows.single),
      contains('gizlendi'),
    );
    api.sharingState = LabReportShareResponse(labShare());
    final older = labConsent()..['policyVersion'] = 'older-text';
    api.records = [ConsentRecordResponse(older)];
    await controller.load();
    expect(controller.sharingEnabled, isFalse);
    expect(controller.needsConsent, isTrue);
    expect(
      controller.sharingLabel(controller.rows.single),
      contains('onay verilmedi'),
    );
    api.records = [ConsentRecordResponse(labConsent(withdrawn: true))];
    await controller.load();
    expect(
      controller.sharingLabel(controller.rows.single),
      contains('onay verilmedi'),
    );
    dietitians.active = false;
    await controller.load();
    expect(
      controller.sharingLabel(controller.rows.single),
      contains('aktif diyetisyen bağlantısı yok'),
    );
    expect(api.shareWrites, 0);
    expect(api.grants, 0);
  });
  test(
    'unknown sharing is distinct from closed; quarantine never implies access',
    () async {
      dietitians.rows = [
        DietitianApi.parsePermission(labPermission(granted: true)),
      ];
      api.records = [ConsentRecordResponse(labConsent())];
      api.shareFails = true;
      await controller.load();
      expect(
        controller.sharingLabel(controller.rows.single),
        contains('doğrulanamadı'),
      );
      api.shareFails = false;
      api.sharingState = LabReportShareResponse(labShare(granted: true));
      api.reports = [historyReport(status: 'quarantined')];
      await controller.load();
      expect(
        controller.sharingLabel(controller.rows.single),
        contains('Güvenlik kontrolünden geçince'),
      );
    },
  );
  test('deletion locks double click and refreshes after 204', () async {
    await controller.load();
    final done = Completer<void>();
    api.pendingRemove = done.future;
    final first = controller.remove(labId);
    await controller.remove(labId);
    expect(api.deletes, 1);
    done.complete();
    await first;
    expect(controller.rows, isEmpty);
    expect(controller.hasMore, isFalse);
    expect(controller.message, contains('Kalıcı temizlik sunucuda'));
  });
  test(
    'uncertain DELETE reconciles with GET, never retries a write automatically',
    () async {
      await controller.load();
      api.failure = const LabApiException('Lost', uncertain: true);
      await controller.remove(labId);
      expect(controller.pendingDelete, labId);
      await controller.remove(labId);
      expect(api.deletes, 1);
      api.missing = true;
      await controller.checkDeletion();
      expect(controller.pendingDelete, isNull);
      expect(api.deletes, 1);
      expect(api.reads, 1);
    },
  );
  test(
    'uncertain delete that still exists requires another explicit action',
    () async {
      await controller.load();
      api.failure = const LabApiException('Lost', uncertain: true);
      await controller.remove(labId);
      await controller.checkDeletion();
      expect(api.deletes, 1);
      expect(controller.pendingDelete, isNull);
      expect(controller.message, contains('hâlâ mevcut'));
    },
  );
  test(
    'background/disposal ignore late list and owner switch clears all metadata',
    () async {
      final done =
          Completer<({List<LabReportSummaryResponse> items, int totalCount})>();
      api.pendingList = done.future;
      final load = controller.load();
      controller.setForeground(false);
      done.complete((items: [historyReport()], totalCount: 1));
      await load;
      expect(controller.rows, isEmpty);
      controller.setForeground(true);
      api.pendingList = null;
      await controller.load();
      session.changeOwner();
      expect(controller.rows, isEmpty);
      expect(controller.shares, isEmpty);
      expect(controller.authorized, isFalse);
      await controller.load();
      expect(api.lists, 2);
    },
  );
  test(
    'ended sharing remains selected but access is closed; historical consent can be withdrawn',
    () async {
      dietitians.active = false;
      api.current = historyReport();
      final otherConsent = {
        ...labConsent(),
        'id': labDocId,
        'policyVersion': 'old-policy',
      };
      api.records = [ConsentRecordResponse(otherConsent)];
      api.sharingState = LabReportShareResponse(labShare(granted: true));
      final sharing = LabSharingController(
        api,
        dietitians,
        labRelationship,
        reportId: labId,
      );
      addTearDown(sharing.dispose);
      await sharing.load();
      expect(sharing.accessLabel, contains('ilişki aktif değil'));
      expect(sharing.canEnable, isFalse);
      expect(sharing.canUnhideDocument, isFalse);
      expect(sharing.consent?.id, labDocId);
      await sharing.withdrawConsent(consentId: labDocId);
      expect(api.withdrawals, 1);
    },
  );
  for (final entry in {
    null: 'başlatılmadı',
    'queued': 'sırada',
    'processing': 'sürüyor',
    'succeeded': 'tamamlandı',
    'failed': 'başarısız',
    'cancelled': 'iptal',
  }.entries) {
    test(
      'metadata status ${entry.key} is operational, not a clinical result',
      () {
        expect(labProcessingLabel(entry.key), contains(entry.value));
      },
    );
  }
}
