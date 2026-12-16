import 'package:flutter/foundation.dart';
import '../../core/network/json_api.dart';

abstract final class LabJson {
  static Never invalid() =>
      throw const FormatException('Invalid lab metadata.');
  static Map<String, dynamic> object(
    Object? v,
    List<String> keys, {
    List<String> forbidden = const [],
  }) {
    final object = jsonObjectWithKeys(v, keys, forbidden: forbidden);
    if (object == null) {
      invalid();
    }
    return object;
  }

  static String id(Object? v) {
    if (v is! String ||
        v == '00000000-0000-0000-0000-000000000000' ||
        !RegExp(
          r'^[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$',
        ).hasMatch(v)) {
      invalid();
    }
    return v;
  }

  static String text(Object? v, {int max = 2000, bool empty = false}) {
    if (v is! String ||
        !empty && v.trim().isEmpty ||
        v.runes.length > max ||
        v.contains('\u0000')) {
      invalid();
    }
    return v;
  }

  static String choice(Object? v, List<String> options) {
    if (!options.contains(v)) invalid();
    return v as String;
  }

  static DateTime instant(Object? v) {
    if (v is! String || !RegExp(r'(Z|[+-]\d{2}:\d{2})$').hasMatch(v)) invalid();
    final t = DateTime.tryParse(v);
    if (t == null) invalid();
    return t.toUtc();
  }

  static String date(Object? v) {
    if (v is! String || !RegExp(r'^\d{4}-\d{2}-\d{2}$').hasMatch(v)) invalid();
    final d = DateTime.tryParse(v);
    if (d == null || d.toIso8601String().substring(0, 10) != v) invalid();
    return v;
  }

  static List<T> list<T>(
    Object? v,
    T Function(Object?) parse, {
    int max = 100,
  }) {
    if (v is! List || v.length > max) invalid();
    return List.unmodifiable(v.map(parse));
  }
}

class LabDocumentSummary {
  LabDocumentSummary(Object? v) {
    final j = LabJson.object(
      v,
      [
        'id',
        'originalFileName',
        'mediaType',
        'sizeBytes',
        'pageCount',
        'status',
      ],
      forbidden: const ['storageKey'],
    );
    id = LabJson.id(j['id']);
    name = LabJson.text(j['originalFileName']);
    mediaType = LabJson.choice(j['mediaType'], [
      'application/pdf',
      'image/jpeg',
      'image/png',
    ]);
    if (j['sizeBytes'] is! int ||
        j['sizeBytes'] <= 0 ||
        j['sizeBytes'] > 20 * 1024 * 1024) {
      LabJson.invalid();
    }
    size = j['sizeBytes'];
    final count = j['pageCount'];
    if (count != null && (count is! int || count < 1 || count > 20) ||
        mediaType == 'application/pdf' && count == null) {
      LabJson.invalid();
    }
    pageCount = count;
    status = LabJson.choice(j['status'], [
      'quarantined',
      'clean',
      'rejected',
      'pending_deletion',
      'deleted',
    ]);
  }
  late final String id, name, mediaType, status;
  late final int size;
  late final int? pageCount;
}

class LabReportSummaryResponse {
  LabReportSummaryResponse(Object? v) {
    final j = LabJson.object(
      v,
      [
        'id',
        'clientId',
        'source',
        'labName',
        'collectedAt',
        'collectedDate',
        'createdAt',
        'updatedAt',
        'versionNumber',
        'processingStatus',
        'verificationStatus',
        'document',
        // Unverified clinical content never belongs in the client's history.
      ],
      forbidden: const ['results', 'insights', 'referenceEvaluation'],
    );
    id = LabJson.id(j['id']);
    clientId = LabJson.id(j['clientId']);
    source = LabJson.choice(j['source'], ['document', 'manual']);
    labName = j['labName'] == null
        ? null
        : LabJson.text(j['labName'], max: 200, empty: true);
    collectedAt = j['collectedAt'] == null
        ? null
        : LabJson.instant(j['collectedAt']);
    collectedDate = j['collectedDate'] == null
        ? null
        : LabJson.date(j['collectedDate']);
    if (collectedAt != null && collectedDate != null) LabJson.invalid();
    createdAt = LabJson.instant(j['createdAt']);
    updatedAt = LabJson.instant(j['updatedAt']);
    if (updatedAt.isBefore(createdAt) ||
        j['versionNumber'] is! int ||
        j['versionNumber'] < 1) {
      LabJson.invalid();
    }
    version = j['versionNumber'];
    processingStatus = j['processingStatus'] == null
        ? null
        : LabJson.choice(j['processingStatus'], [
            'queued',
            'processing',
            'succeeded',
            'failed',
            'cancelled',
          ]);
    verificationStatus = LabJson.choice(j['verificationStatus'], [
      'unverified',
      'verified',
      'stale',
    ]);
    document = j['document'] == null ? null : LabDocumentSummary(j['document']);
    if (source == 'document' && document == null ||
        source == 'manual' && document != null) {
      LabJson.invalid();
    }
  }
  late final String id, clientId, source, verificationStatus;
  late final String? labName, collectedDate, processingStatus;
  late final DateTime? collectedAt;
  late final DateTime createdAt, updatedAt;
  late final int version;
  late final LabDocumentSummary? document;
}

class LabReportShareResponse {
  LabReportShareResponse(Object? v) {
    final j = LabJson.object(v, [
      'id',
      'labReportId',
      'relationshipId',
      'isGranted',
      'createdAt',
      'updatedAt',
    ]);
    id = j['id'] == null ? null : LabJson.id(j['id']);
    reportId = LabJson.id(j['labReportId']);
    relationshipId = LabJson.id(j['relationshipId']);
    if (j['isGranted'] is! bool) LabJson.invalid();
    granted = j['isGranted'];
    createdAt = j['createdAt'] == null ? null : LabJson.instant(j['createdAt']);
    updatedAt = j['updatedAt'] == null ? null : LabJson.instant(j['updatedAt']);
    // No stored row means the report is covered by the relationship-wide consent
    // (isGranted=true); a stored false row means the owner hid it.
    if (id == null
        ? (!granted || createdAt != null || updatedAt != null)
        : (createdAt == null ||
              updatedAt == null ||
              updatedAt!.isBefore(createdAt!))) {
      LabJson.invalid();
    }
  }
  late final String reportId, relationshipId;
  late final String? id;
  late final bool granted;
  late final DateTime? createdAt, updatedAt;
}

class ConsentRecordResponse {
  ConsentRecordResponse(Object? v) {
    final j = LabJson.object(v, [
      'id',
      'relationshipId',
      'consentType',
      'scope',
      'granted',
      'policyVersion',
      'recordedAt',
      'withdrawnAt',
    ]);
    id = LabJson.id(j['id']);
    relationshipId = LabJson.id(j['relationshipId']);
    if (j['consentType'] != 'lab_report_sharing' ||
        j['scope'] != 'relationship' ||
        j['granted'] is! bool) {
      LabJson.invalid();
    }
    granted = j['granted'];
    policyVersion = LabJson.text(j['policyVersion'], max: 100);
    recordedAt = LabJson.instant(j['recordedAt']);
    withdrawnAt = j['withdrawnAt'] == null
        ? null
        : LabJson.instant(j['withdrawnAt']);
    if (withdrawnAt != null && withdrawnAt!.isBefore(recordedAt)) {
      LabJson.invalid();
    }
  }
  late final String id, relationshipId, policyVersion;
  late final bool granted;
  late final DateTime recordedAt;
  late final DateTime? withdrawnAt;
  bool get active => granted && withdrawnAt == null;
}

class LabConsentPolicy {
  LabConsentPolicy(Object? value) {
    final json = LabJson.object(value, [
      'policyVersion',
      'policyText',
      'policyTextHash',
    ]);
    version = LabJson.text(json['policyVersion'], max: 100);
    text = LabJson.text(json['policyText'], max: 32 * 1024);
    textHash = LabJson.text(json['policyTextHash'], max: 64);
    if (!RegExp(r'^[a-f0-9]{64}$').hasMatch(textHash)) LabJson.invalid();
  }

  late final String version, text, textHash;
}

class LabReportCapabilities {
  LabReportCapabilities(Object? value) {
    final json = LabJson.object(value, [
      'policy',
      'isSynthetic',
      'legacyPolicyVersion',
      'canUpload',
      'canCreateConsent',
      'canShare',
    ]);
    policy = json['policy'] == null ? null : LabConsentPolicy(json['policy']);
    isSynthetic = _flag(json['isSynthetic']);
    final legacy = json['legacyPolicyVersion'];
    legacyPolicyVersion = legacy == null
        ? null
        : LabJson.text(legacy, max: 100);
    final upload = _flag(json['canUpload']);
    final createConsent = _flag(json['canCreateConsent']);
    final share = _flag(json['canShare']);
    if (policy == null && (upload || createConsent || share || isSynthetic) ||
        !isSynthetic && legacy != null) {
      LabJson.invalid();
    }
    final allowed = !isSynthetic || kDebugMode;
    canUpload = allowed && upload;
    canCreateConsent = allowed && createConsent;
    canShare = allowed && share;
  }

  static bool _flag(Object? value) => value is bool ? value : LabJson.invalid();
  late final LabConsentPolicy? policy;
  late final String? legacyPolicyVersion;
  late final bool isSynthetic, canUpload, canCreateConsent, canShare;
}
