import 'dart:async';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_controller.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_upload_controller.dart';
import 'lab_report_test_support.dart';

void main() {
  for (final status in [
    'quarantined',
    'clean',
    'rejected',
    'pending_deletion',
    'deleted',
  ]) {
    test(
      'metadata document status $status',
      () => expect(
        LabReportSummaryResponse(labSummary(status: status)).document!.status,
        status,
      ),
    );
  }
  for (final kind in [
    'results',
    'insights',
    'extra',
    'page',
    'size',
    'date',
    'owner',
    'clinical',
  ]) {
    test('metadata rejects malformed/clinical content $kind', () {
      final j = labSummary();
      switch (kind) {
        case 'results':
          j['results'] = [];
        case 'insights':
          j['insights'] = [];
        case 'extra':
          (j['document'] as Map)['storageKey'] = 'private';
        case 'page':
          (j['document'] as Map)['pageCount'] = 21;
        case 'size':
          (j['document'] as Map)['sizeBytes'] = 20 * 1024 * 1024 + 1;
        case 'date':
          j['collectedDate'] = '2026-02-31';
        case 'owner':
          j['clientId'] = 'bad';
        case 'clinical':
          j['referenceEvaluation'] = 'normal';
      }
      expect(() => LabReportSummaryResponse(j), throwsFormatException);
    });
  }
  test('non-sensitive fields added later by the backend are ignored', () {
    final j = labSummary()..['newField'] = 'synthetic';
    (j['document'] as Map)['newField'] = 1;
    expect(LabReportSummaryResponse(j).id, labSummary()['id']);
  });
  test('withdrawal keeps historical acceptance but closes active consent', () {
    final r = ConsentRecordResponse(labConsent(withdrawn: true));
    expect(r.granted, isTrue);
    expect(r.active, isFalse);
  });
  test(
    'lab category accepts nullable/historical consent; other categories reject it',
    () {
      expect(
        DietitianApi.parsePermission(
          labPermission(granted: true),
        ).consentRecordId,
        labConsentId,
      );
      expect(
        DietitianApi.parsePermission(
          labPermission(granted: false, consentId: null),
        ).isGranted,
        isFalse,
      );
      final j = labPermission(granted: true, consentId: null);
      expect(
        () => DietitianApi.parsePermission(j),
        throwsA(isA<DietitianApiException>()),
      );
      j['category'] = 'meal_logs';
      j['consentRecordId'] = labConsentId;
      expect(
        () => DietitianApi.parsePermission(j),
        throwsA(isA<DietitianApiException>()),
      );
    },
  );
  group('upload', () {
    late LabSession s;
    late LabDietitianFake d;
    late LabTestApi api;
    late LabUploadController c;
    setUp(() async {
      s = LabSession();
      d = LabDietitianFake(s);
      api = LabTestApi(s, d);
      c = LabUploadController(api, d);
      await c.loadCapabilities();
    });
    tearDown(() {
      c.dispose();
      s.dispose();
    });
    test('selection and removal never upload', () {
      c.select(selectedLab());
      expect(api.uploads, 0);
      c.select(null);
      expect(c.document, isNull);
    });
    test(
      'a newly closed server capability blocks bytes before upload',
      () async {
        c.select(selectedLab());
        expect(c.canUpload, isTrue);
        api.capabilityResponse = LabReportCapabilities(
          labCapabilities(enabled: false),
        );
        await c.upload();
        expect(api.uploads, 0);
        expect(c.canUpload, isFalse);
        expect(c.error, contains('durumu değişti'));
      },
    );
    test(
      'upload without dietitian creates no consent/category/share',
      () async {
        d.active = false;
        await c.loadRelationship();
        c.select(selectedLab());
        await c.upload();
        expect(api.uploads, 1);
        expect(c.uploaded, isNotNull);
        expect(c.message, contains('güvenlik kontrolünden geçince'));
        expect(api.consentCreates, 0);
        expect(api.grants, 0);
        expect(api.shareWrites, 0);
      },
    );
    test('unknown result blocks new and repeated uploads', () async {
      c.select(selectedLab());
      api.failure = const LabApiException('Ağ', uncertain: true);
      await c.upload();
      await c.upload();
      c.select(selectedLab(mime: 'image/png'));
      expect(api.uploads, 1);
      expect(c.uncertain, isTrue);
      expect(c.document!.mediaType, 'application/pdf');
    });
    test('upload does not wait for the relationship lookup', () async {
      final pending = Completer<DietitianPage<RelationshipResponse>>();
      d.pending = pending.future;
      final loading = c.loadRelationship();
      c.select(selectedLab());
      await c.upload();
      expect(c.loading, isTrue);
      expect(api.uploads, 1);
      pending.complete((items: <RelationshipResponse>[], totalCount: 0));
      await loading;
      expect(c.loading, isFalse);
      expect(c.ready, isTrue);
    });
    test('double click and response wait never show early success', () async {
      c.select(selectedLab());
      final future = Completer<LabReportSummaryResponse>();
      api.pendingUpload = future.future;
      final saving = c.upload();
      await c.upload();
      expect(api.uploads, 1);
      expect(c.progress, .5);
      expect(c.uploaded, isNull);
      future.complete(LabReportSummaryResponse(labSummary()));
      await saving;
      await c.upload();
      expect(api.uploads, 1);
    });
    test('owner change clears a pending document', () async {
      c.select(selectedLab());
      s.changeOwner();
      expect(c.document, isNull);
      expect(c.canUpload, isFalse);
      expect(c.labName, isEmpty);
    });
    test(
      'metadata is optional and no extracted values enter payload',
      () async {
        c.select(selectedLab());
        c.metadata(name: 'Sentetik Laboratuvar', date: DateTime(2026, 11, 30));
        await c.upload();
        expect(api.lastUpload!.labName, 'Sentetik Laboratuvar');
        expect(api.lastUpload!.collectedDate, '2026-11-30');
      },
    );
  });
  group('sharing', () {
    late LabSession s;
    late LabDietitianFake d;
    late LabTestApi api;
    late LabSharingController c;
    setUp(() {
      s = LabSession();
      d = LabDietitianFake(s);
      api = LabTestApi(s, d);
      c = LabSharingController(api, d, labRelationship, reportId: labId);
    });
    tearDown(() {
      c.dispose();
      s.dispose();
    });
    void existing() {
      api.records = [ConsentRecordResponse(labConsent())];
      d.rows = [DietitianApi.parsePermission(labPermission(granted: true))];
    }

    test(
      'legacy sharing consent never silently upgrades the manual purpose',
      () async {
        api.capabilityResponse = LabReportCapabilities(
          labCapabilities(synthetic: true),
        );
        final legacy = labConsent();
        legacy['id'] = labPermissionId;
        legacy['policyVersion'] = legacyLabPolicyVersion;
        api.records = [ConsentRecordResponse(legacy)];
        d.rows = [
          DietitianApi.parsePermission(
            labPermission(granted: true, consentId: labPermissionId),
          ),
        ];
        await c.load();
        expect(c.consent?.policyVersion, legacyLabPolicyVersion);
        expect(c.manualConsent, isNull);
        expect(api.grants, 0);
        expect(c.canCreateConsent, isFalse);
        c.reviewPolicy(true);
        expect(c.canCreateConsent, isTrue);
        await c.createConsent();
        expect(api.grants, 0);
        expect(api.shareWrites, 0);
        expect(c.manualConsent?.policyVersion, labPolicyVersion);
        expect(api.consentCreates, 1);
        expect(c.permission?.consentRecordId, labPermissionId);
        expect(c.canGrantPermission, isTrue);
        await c.grantPermission();
        expect(api.grants, 1);
        expect(c.permission?.consentRecordId, labConsentId);
        expect(api.shareWrites, 0);
      },
    );

    test('loading metadata never grants anything', () async {
      await c.load();
      expect(c.ready, isTrue);
      expect(api.consentCreates, 0);
      expect(api.grants, 0);
      expect(api.shareWrites, 0);
    });
    test(
      'consent requires explicit review and never opens category/report',
      () async {
        await c.load();
        await c.createConsent();
        expect(api.consentCreates, 0);
        c.reviewPolicy(true);
        await c.createConsent();
        expect(api.consentCreates, 1);
        expect(api.grants, 0);
        expect(api.shareWrites, 0);
      },
    );
    test('changed active relationship prevents new consent', () async {
      await c.load();
      c.reviewPolicy(true);
      d.active = false;
      await c.createConsent();
      expect(api.consentCreates, 0);
    });
    test('grant is a separate action requiring consent', () async {
      await c.load();
      await c.grantPermission();
      expect(api.grants, 0);
      api.records = [ConsentRecordResponse(labConsent())];
      await c.load();
      await c.grantPermission();
      expect(api.grants, 1);
      expect(api.shareWrites, 0);
    });
    test(
      'one reviewed action records consent and binds the category; no per-report step',
      () async {
        await c.load();
        expect(c.enabled, isFalse);
        expect(c.canEnable, isFalse);
        await c.enableSharing();
        expect(api.consentCreates, 0);
        c.reviewPolicy(true);
        expect(c.canEnable, isTrue);
        await c.enableSharing();
        expect(api.consentCreates, 1);
        expect(api.grants, 1);
        expect(api.shareWrites, 0);
        expect(c.enabled, isTrue);
        expect(c.permission?.consentRecordId, labConsentId);
        expect(c.policyReviewed, isFalse);
      },
    );
    test(
      'a consent to an older text is not shown as sharing and is replaced by one action',
      () async {
        final old = labConsent();
        old['id'] = labPermissionId;
        old['policyVersion'] = 'older-text';
        api.records = [ConsentRecordResponse(old)];
        d.rows = [
          DietitianApi.parsePermission(
            labPermission(granted: true, consentId: labPermissionId),
          ),
        ];
        await c.load();
        expect(c.enabled, isFalse);
        expect(c.canDisable, isTrue);
        c.reviewPolicy(true);
        await c.enableSharing();
        expect(api.consentCreates, 1);
        expect(api.grants, 1);
        expect(c.enabled, isTrue);
        expect(c.permission?.consentRecordId, labConsentId);
      },
    );
    test('enabling reuses a consent already given on another device', () async {
      api.records = [ConsentRecordResponse(labConsent())];
      await c.load();
      c.reviewPolicy(true);
      await c.enableSharing();
      expect(api.consentCreates, 0);
      expect(api.grants, 1);
      expect(c.enabled, isTrue);
    });
    test('enabling needs an active relationship', () async {
      await c.load();
      c.reviewPolicy(true);
      d.active = false;
      await c.enableSharing();
      expect(api.consentCreates, 0);
      expect(api.grants, 0);
    });
    test('stopping withdraws the linked consent only', () async {
      existing();
      await c.load();
      expect(c.enabled, isTrue);
      await c.disableSharing();
      expect(api.withdrawals, 1);
      expect(api.grants, 0);
      expect(c.enabled, isFalse);
    });
    test(
      'a report is included by default and can be hidden and shown again',
      () async {
        existing();
        await c.load();
        expect(c.share!.granted, isTrue);
        expect(c.canUnhideDocument, isFalse);
        await c.setDocumentSharing(false);
        expect(api.shareWrites, 1);
        expect(c.share!.granted, isFalse);
        expect(c.accessLabel, contains('gizlendi'));
        await c.setDocumentSharing(true);
        expect(api.shareWrites, 2);
        expect(c.share!.granted, isTrue);
      },
    );
    test(
      'permission revocation works after relationship ends and clears no other category',
      () async {
        existing();
        d.active = false;
        await c.load();
        expect(c.activeRelationship, isFalse);
        await c.revokePermission();
        expect(api.grants, 1);
        expect(c.permission!.isGranted, isFalse);
        expect(api.withdrawals, 0);
        expect(api.shareWrites, 0);
      },
    );
    test(
      'consent withdrawal uses backend cascade, no extra permission write',
      () async {
        existing();
        d.active = false;
        await c.load();
        await c.withdrawConsent();
        expect(api.withdrawals, 1);
        expect(api.grants, 0);
        expect(c.permission!.isGranted, isFalse);
        expect(c.consents.single.active, isFalse);
      },
    );
    test('report sharing can be closed with no active relationship', () async {
      existing();
      d.active = false;
      api.sharingState = LabReportShareResponse(labShare(granted: true));
      await c.load();
      await c.setDocumentSharing(false);
      expect(api.shareWrites, 1);
      expect(c.share!.granted, isFalse);
      expect(api.withdrawals, 0);
    });
    test(
      'report metadata failure still permits closing verified sharing',
      () async {
        existing();
        api.sharingState = LabReportShareResponse(labShare(granted: true));
        api.reportReadFails = true;
        await c.load();
        expect(c.shareReady, isTrue);
        expect(c.canHideDocument, isTrue);
        await c.setDocumentSharing(false);
        expect(c.share!.granted, isFalse);
        expect(api.shareWrites, 1);
      },
    );
    test(
      'report sharing read failure still permits withdrawing consent',
      () async {
        existing();
        api.shareReadFails = true;
        await c.load();
        expect(c.shareReady, isFalse);
        expect(c.documentError, isNotNull);
        await c.withdrawConsent();
        expect(api.withdrawals, 1);
        expect(c.permission!.isGranted, isFalse);
        expect(api.shareWrites, 0);
      },
    );
    test(
      'lost consent response is reconciled by reads, never auto POST',
      () async {
        await c.load();
        c.reviewPolicy(true);
        api.failure = const LabApiException('Ağ', uncertain: true);
        await c.createConsent();
        expect(c.uncertain, isTrue);
        await c.load();
        expect(c.uncertain, isFalse);
        expect(c.available, isTrue);
        expect(c.message, contains('önceki işlem doğrulanmadı'));
        expect(api.consentCreates, 1);
        api.records = [ConsentRecordResponse(labConsent())];
        await c.load();
        expect(c.uncertain, isFalse);
      },
    );
    test(
      'mismatched fresh permission releases uncertainty and allows explicit revocation',
      () async {
        existing();
        await c.load();
        api.failure = const LabApiException('Lost', uncertain: true);
        await c.revokePermission();
        expect(c.uncertain, isTrue);
        expect(api.grants, 1);
        await c.load();
        expect(c.available, isTrue);
        expect(c.uncertain, isFalse);
        expect(c.permission!.isGranted, isTrue);
        expect(c.message, contains('önceki işlem doğrulanmadı'));
        expect(api.grants, 1);
        api.failure = null;
        await c.revokePermission();
        expect(api.grants, 2);
        expect(c.permission!.isGranted, isFalse);
      },
    );
    test(
      'failed refresh retains lock; full fresh read unblocks consent withdrawal without replay',
      () async {
        existing();
        await c.load();
        api.failure = const LabApiException('Lost', uncertain: true);
        await c.withdrawConsent();
        expect(c.uncertain, isTrue);
        api.consentReadFails = true;
        await c.load();
        expect(c.uncertain, isTrue);
        expect(c.available, isFalse);
        api.consentReadFails = false;
        await c.load();
        expect(c.uncertain, isFalse);
        expect(c.available, isTrue);
        expect(c.consent!.active, isTrue);
        expect(api.withdrawals, 1);
        api.failure = null;
        await c.withdrawConsent();
        expect(api.withdrawals, 2);
      },
    );
    test(
      'fresh opposite share selection is not reported as successful or automatically replayed',
      () async {
        existing();
        api.sharingState = LabReportShareResponse(labShare(granted: true));
        await c.load();
        api.failure = const LabApiException('Lost', uncertain: true);
        await c.setDocumentSharing(false);
        await c.load();
        expect(c.share!.granted, isTrue);
        expect(c.uncertain, isFalse);
        expect(c.available, isTrue);
        expect(api.shareWrites, 1);
        expect(c.message, contains('önceki işlem doğrulanmadı'));
      },
    );
    test('owner change and background clear policy review', () async {
      await c.load();
      c.reviewPolicy(true);
      c.setForeground(false);
      expect(c.policyReviewed, isFalse);
      expect(c.available, isFalse);
      s.changeOwner();
      expect(c.consents, isEmpty);
      expect(c.report, isNull);
      expect(c.authorized, isFalse);
    });
  });
}
