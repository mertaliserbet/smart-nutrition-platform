import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';
import 'package:smart_nutrition_mobile/core/network/document_upload.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'meal_log_test_support.dart';

const labId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const labDocId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const labRelationId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const labConsentId = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';
const labPermissionId = 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee';
const labExpertId = 'ffffffff-ffff-4fff-8fff-ffffffffffff';
const labProfileId = '22222222-2222-4222-8222-222222222222';
const labInstant = '2026-11-30T12:00:00Z';
const labPolicyVersion = 'test-policy-v2';
const legacyLabPolicyVersion = 'test-policy-v1';
const labPolicyHash =
    '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef';

Map<String, Object?> labCapabilities({
  bool enabled = true,
  bool synthetic = false,
}) => {
  'policy': enabled
      ? {
          'policyVersion': labPolicyVersion,
          'policyText': 'Yalnız otomatik test için örnek metin.',
          'policyTextHash': labPolicyHash,
        }
      : null,
  'isSynthetic': synthetic,
  'legacyPolicyVersion': synthetic ? legacyLabPolicyVersion : null,
  'canUpload': enabled,
  'canCreateConsent': enabled,
  'canShare': enabled,
};
Map<String, Object?> labSummary({
  String status = 'quarantined',
  String mime = 'application/pdf',
  int size = 100,
}) => {
  'id': labId,
  'clientId': labProfileId,
  'source': 'document',
  'labName': null,
  'collectedAt': null,
  'collectedDate': null,
  'createdAt': labInstant,
  'updatedAt': labInstant,
  'versionNumber': 1,
  'processingStatus': null,
  'verificationStatus': 'unverified',
  'document': {
    'id': labDocId,
    'originalFileName': 'tahlil-belgesi.pdf',
    'mediaType': mime,
    'sizeBytes': size,
    'pageCount': mime == 'application/pdf' ? 1 : null,
    'status': status,
  },
};
Map<String, Object?> labConsent({bool withdrawn = false}) => {
  'id': labConsentId,
  'relationshipId': labRelationId,
  'consentType': 'lab_report_sharing',
  'scope': 'relationship',
  'granted': true,
  'policyVersion': labPolicyVersion,
  'recordedAt': labInstant,
  'withdrawnAt': withdrawn ? '2026-11-30T12:01:00Z' : null,
};
// Without a stored row a report is included (isGranted=true); hiding stores a false row.
Map<String, Object?> labShare({bool granted = true, bool stored = false}) => {
  'id': stored || !granted ? labPermissionId : null,
  'labReportId': labId,
  'relationshipId': labRelationId,
  'isGranted': granted,
  'createdAt': stored || !granted ? labInstant : null,
  'updatedAt': stored || !granted ? labInstant : null,
};
Map<String, Object?> labPermission({
  bool granted = false,
  String? consentId = labConsentId,
}) => {
  'id': labPermissionId,
  'relationshipId': labRelationId,
  'category': 'lab_reports',
  'isGranted': granted,
  'consentRecordId': consentId,
  'createdAt': labInstant,
  'updatedAt': labInstant,
};
const labRelationship = RelationshipResponse(
  id: labRelationId,
  clientId: labProfileId,
  dietitianId: labExpertId,
  status: 'active',
);

Uint8List labPng() => base64Decode(
  'iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEUlEQVR4nGP4cJcBjhiI4wAA/HIc0VX3q0AAAAAASUVORK5CYII=',
);
LabSelectedDocument selectedLab({String mime = 'application/pdf'}) =>
    LabSelectedDocument(
      bytes: mime == 'application/pdf'
          ? Uint8List.fromList('%PDF-1.4 synthetic fixture'.codeUnits)
          : labPng(),
      name: 'Sentetik belge',
      mediaType: mime,
      pages: 1,
      preview: labPng(),
    );

class LabDietitianFake extends DietitianApi {
  LabDietitianFake(super.session);
  bool active = true;
  List<DataSharingPermission> rows = [];
  Future<DietitianPage<RelationshipResponse>>? pending;
  @override
  Future<DietitianPage<RelationshipResponse>> relationships({
    required String status,
    int page = 1,
  }) async =>
      pending ??
      (
        items: active ? [labRelationship] : <RelationshipResponse>[],
        totalCount: active ? 1 : 0,
      );
  @override
  Future<List<DataSharingPermission>> permissions(
    String relationshipId,
  ) async => rows;
}

class LabTestApi extends LabReportsApi {
  LabTestApi(super.session, this.dietitians);
  final LabDietitianFake dietitians;
  LabReportCapabilities capabilityResponse = LabReportCapabilities(
    labCapabilities(),
  );
  @override
  Future<LabReportCapabilities> capabilities() async => capabilityResponse;
  int uploads = 0,
      reads = 0,
      grants = 0,
      consentCreates = 0,
      withdrawals = 0,
      shareWrites = 0,
      consentReads = 0;
  ApiDocumentUpload? lastUpload;
  LabReportSummaryResponse current = LabReportSummaryResponse(labSummary());
  List<ConsentRecordResponse> records = [];
  LabReportShareResponse sharingState = LabReportShareResponse(labShare());
  LabApiException? failure;
  bool consentReadFails = false,
      reportReadFails = false,
      shareReadFails = false;
  Future<LabReportSummaryResponse>? pendingUpload;
  @override
  Future<LabReportSummaryResponse> upload(ApiDocumentUpload upload) async {
    uploads++;
    lastUpload = upload;
    upload.onProgress?.call(.5);
    if (failure != null) throw failure!;
    return pendingUpload ??
        LabReportSummaryResponse(
          labSummary(size: upload.bytes.length, mime: upload.mimeType),
        );
  }

  @override
  Future<LabReportSummaryResponse> get(String id) async {
    reads++;
    if (reportReadFails) throw const LabApiException('Belge okunamadı.');
    return current;
  }

  @override
  Future<LabReportShareResponse> sharing(
    String report,
    String relationship,
  ) async {
    if (shareReadFails) {
      throw const LabApiException('Belge paylaşımı okunamadı.');
    }
    return sharingState;
  }

  @override
  Future<List<ConsentRecordResponse>> consents(String relationship) async {
    consentReads++;
    if (consentReadFails) throw const LabApiException('Onay durumu okunamadı.');
    return records;
  }

  @override
  Future<ConsentRecordResponse> consent(
    String relationship,
    LabConsentPolicy policy,
  ) async {
    consentCreates++;
    if (failure != null) throw failure!;
    final c = ConsentRecordResponse(labConsent());
    records = [c];
    return c;
  }

  @override
  Future<void> withdraw(String id) async {
    withdrawals++;
    if (failure != null) throw failure!;
    records = [ConsentRecordResponse(labConsent(withdrawn: true))];
    dietitians.rows = [
      DietitianApi.parsePermission(labPermission(granted: false)),
    ];
  }

  @override
  Future<DataSharingPermission> setPermission(
    String relationship,
    bool granted, {
    DataSharingPermission? current,
    String? consentId,
  }) async {
    grants++;
    if (failure != null) throw failure!;
    final p = DietitianApi.parsePermission(
      labPermission(granted: granted, consentId: consentId),
    );
    dietitians.rows = [p];
    return p;
  }

  @override
  Future<LabReportShareResponse> setSharing(
    String report,
    String relationship,
    bool granted,
  ) async {
    shareWrites++;
    if (failure != null) throw failure!;
    sharingState = LabReportShareResponse(
      labShare(granted: granted, stored: true),
    );
    return sharingState;
  }
}

class LabPdfFake extends LabPdfReader {
  int pages = 1;
  int reads = 0;
  bool rejected = false;
  @override
  Future<({int pages, Uint8List preview})> read(
    Uint8List bytes, {
    int page = 1,
  }) async {
    reads++;
    if (rejected) throw const LabDocumentException('PDF açılamadı.');
    return (pages: pages, preview: labPng());
  }
}

class LabPickerFake extends LabDocumentPicker {
  LabPickerFake() : super(pdf: LabPdfFake());
  LabSelectedDocument? next;
  LabDocumentException? failure;
  final sources = <LabDocumentSource>[];
  @override
  Future<LabSelectedDocument?> pick(LabDocumentSource source) async {
    sources.add(source);
    if (failure != null) throw failure!;
    return next;
  }

  @override
  Future<void> discardLostSelection() async {}
}

class LabSession extends MealTestSession {}
