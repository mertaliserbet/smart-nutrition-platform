import 'dart:async';
import 'dart:io';
import '../../core/network/document_upload.dart';
import '../../core/network/document_download.dart';
import '../../core/network/json_api.dart';
import '../auth/auth_session.dart';
import '../auth/login_api.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_report_models.dart';

class LabApiException implements Exception {
  const LabApiException(this.message, {this.status, this.uncertain = false});
  final String message;
  final int? status;
  final bool uncertain;
}

class LabReportsApi {
  LabReportsApi(this.session);
  final AuthSession session;
  static const root = '/api/v1/lab-reports';
  static const pageSize = 10;

  Future<LabReportCapabilities> capabilities() => _call(
    () => session.authorizedRequest(
      path: '/api/v1/consent-records/policy',
      profileContext: 'client',
      maxResponseBytes: 256 * 1024,
    ),
    LabReportCapabilities.new,
  );

  Future<({List<LabReportSummaryResponse> items, int totalCount})> list({
    int page = 1,
  }) {
    if (page < 1 || (page - 1) * pageSize > 2147483647) LabJson.invalid();
    return _call(
      () => session.authorizedRequest(
        path: '$root?page=$page&pageSize=$pageSize',
        profileContext: 'client',
        maxResponseBytes: 256 * 1024,
      ),
      (v) {
        final j = LabJson.object(v, ['items', 'totalCount']);
        final rows = LabJson.list(
          j['items'],
          LabReportSummaryResponse.new,
          max: pageSize,
        );
        final total = j['totalCount'];
        if (total is! int ||
            total < 0 ||
            total > 2147483647 ||
            rows.map((r) => r.id).toSet().length != rows.length ||
            rows.isNotEmpty && (page - 1) * pageSize + rows.length > total) {
          LabJson.invalid();
        }
        return (items: rows, totalCount: total);
      },
    );
  }

  Future<DownloadedDocument> download(ApiDocumentDownload request) =>
      _call(() => session.authorizedDocumentDownload(request), (v) {
        if (v is! DownloadedDocument) LabJson.invalid();
        return v;
      });

  Future<void> delete(String id) {
    LabJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$id',
        method: 'DELETE',
        profileContext: 'client',
      ),
      (v) {
        if (v != null) LabJson.invalid();
      },
      expected: 204,
      mutation: true,
    );
  }

  Future<T> _call<T>(
    Future<JsonApiResponse> Function() send,
    T Function(Object?) parse, {
    int expected = 200,
    bool mutation = false,
    String? unprocessableMessage,
  }) async {
    final owner = session.user?.id;
    try {
      final r = await send();
      if (owner == null ||
          !session.isAuthenticated ||
          session.user?.id != owner) {
        throw LabApiException(
          'Oturum değişti. Yeniden giriş yapın.',
          status: 401,
          uncertain: mutation,
        );
      }
      if (r.statusCode != expected) {
        throw LabApiException(
          switch (r.statusCode) {
            400 =>
              'Belge veya paylaşım isteği kabul edilmedi. Bilgileri kontrol edin.',
            401 => 'Oturumunuz doğrulanamadı. Yeniden giriş yapın.',
            403 =>
              'Bu işlem için aktif diyetisyen bağlantısı, izin ve açık onay koşulları sağlanmıyor.',
            404 => 'Belge veya diyetisyen bağlantısı bulunamadı.',
            409 =>
              'Belge henüz paylaşıma uygun değil veya bağlantı durumu değişti. Durumu yenileyin.',
            412 =>
              'Açık onay metni veya sürümü değişti. Durumu yenileyip güncel metni okuyun.',
            413 => 'Belge en fazla 20 MiB olabilir.',
            415 => 'Yalnız PDF, JPEG veya PNG belgeleri kullanılabilir.',
            422 when apiErrorCode(r.body) == 'lab_image_quality_too_low' =>
              'Fotoğraf okunamayacak kadar bulanık veya küçük. Daha net bir fotoğraf çekin ya da PDF yükleyin.',
            422 =>
              unprocessableMessage ?? 'İşlem sunucu tarafından kabul edilmedi.',
            429 => 'Yükleme kapasitesi dolu. Bir süre sonra yeniden deneyin.',
            _ => 'Belge işlemi tamamlanamadı. Durumu kontrol edin.',
          },
          status: r.statusCode,
          uncertain: mutation && r.statusCode >= 500,
        );
      }
      if (expected == 204 && r.hasBody) LabJson.invalid();
      return parse(r.body);
    } on LabApiException {
      rethrow;
    } on LoginApiException {
      throw LabApiException(
        'Oturumunuz doğrulanamadı. Yeniden giriş yapın.',
        status: 401,
        uncertain: mutation,
      );
    } on HandshakeException {
      throw LabApiException(
        'Güvenli bağlantı kurulamadı.',
        uncertain: mutation,
      );
    } on TimeoutException {
      throw LabApiException('İşlem zaman aşımına uğradı.', uncertain: mutation);
    } on IOException {
      throw LabApiException(
        'Bağlantı kurulamadı veya kesildi.',
        uncertain: mutation,
      );
    } on FormatException {
      throw LabApiException(
        'Sunucu yanıtı doğrulanamadı.',
        uncertain: mutation,
      );
    } on DietitianApiException {
      throw LabApiException(
        'Paylaşım yanıtı doğrulanamadı.',
        uncertain: mutation,
      );
    }
  }

  Future<LabReportSummaryResponse> upload(ApiDocumentUpload upload) async {
    return _call(
      () => session.authorizedDocumentUpload(upload),
      (v) {
        final r = LabReportSummaryResponse(v);
        // Images are stored re-encoded without metadata, so only a PDF keeps
        // the uploaded size; an image's stored size is the server's to report.
        if (r.source != 'document' ||
            r.document!.mediaType != upload.mimeType ||
            (upload.mimeType == 'application/pdf' &&
                r.document!.size != upload.bytes.length)) {
          LabJson.invalid();
        }
        return r;
      },
      expected: 201,
      mutation: true,
      unprocessableMessage:
          'Sunucu belgeyi kabul etmedi. Dosya sınırlarını ve yükleme hizmetinin durumunu kontrol edin.',
    );
  }

  Future<LabReportSummaryResponse> get(String id) {
    LabJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$id',
        profileContext: 'client',
      ),
      (v) {
        final r = LabReportSummaryResponse(v);
        if (r.id != id) LabJson.invalid();
        return r;
      },
    );
  }

  Future<LabReportShareResponse> sharing(String report, String relationship) {
    LabJson.id(report);
    LabJson.id(relationship);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$report/sharing?relationshipId=$relationship',
        profileContext: 'client',
      ),
      (v) {
        final r = LabReportShareResponse(v);
        if (r.reportId != report || r.relationshipId != relationship) {
          LabJson.invalid();
        }
        return r;
      },
    );
  }

  Future<LabReportShareResponse> setSharing(
    String report,
    String relationship,
    bool granted,
  ) {
    LabJson.id(report);
    LabJson.id(relationship);
    return _call(
      () => session.authorizedRequest(
        path: '$root/$report/sharing',
        method: 'PATCH',
        profileContext: 'client',
        payload: {'relationshipId': relationship, 'isGranted': granted},
      ),
      (v) {
        final r = LabReportShareResponse(v);
        if (r.reportId != report ||
            r.relationshipId != relationship ||
            r.granted != granted) {
          LabJson.invalid();
        }
        return r;
      },
      mutation: true,
      unprocessableMessage:
          'Belge paylaşım seçimi kaydedilemedi. Paylaşım durumunu yenileyin.',
    );
  }

  Future<List<ConsentRecordResponse>> consents(String relationship) async {
    LabJson.id(relationship);
    final rows = <ConsentRecordResponse>[];
    final ids = <String>{};
    int? total;
    for (var page = 1; ; page++) {
      final result = await _call(
        () => session.authorizedRequest(
          path:
              '/api/v1/consent-records?relationshipId=$relationship&page=$page&pageSize=100',
          profileContext: 'client',
          maxResponseBytes: 256 * 1024,
        ),
        (v) {
          final j = LabJson.object(v, ['items', 'totalCount']);
          if (j['totalCount'] is! int || j['totalCount'] < 0) LabJson.invalid();
          return (
            items: LabJson.list(j['items'], ConsentRecordResponse.new),
            total: j['totalCount'] as int,
          );
        },
      );
      total ??= result.total;
      if (total != result.total ||
          result.items.isEmpty && rows.length < total) {
        throw const LabApiException('Onay durumu değişti. Yeniden yükleyin.');
      }
      for (final r in result.items) {
        if (r.relationshipId != relationship || !ids.add(r.id)) {
          throw const LabApiException('Onay yanıtı doğrulanamadı.');
        }
        rows.add(r);
      }
      if (rows.length > total) {
        throw const LabApiException('Onay yanıtı doğrulanamadı.');
      }
      if (rows.length == total) return List.unmodifiable(rows);
    }
  }

  Future<ConsentRecordResponse> consent(
    String relationship,
    LabConsentPolicy policy,
  ) {
    LabJson.id(relationship);
    return _call(
      () => session.authorizedPolicyConsent({
        'relationshipId': relationship,
        'consentType': 'lab_report_sharing',
        'scope': 'relationship',
        'granted': true,
        'policyVersion': policy.version,
      }, policy.textHash),
      (v) {
        final r = ConsentRecordResponse(v);
        if (r.relationshipId != relationship ||
            !r.active ||
            r.policyVersion != policy.version) {
          LabJson.invalid();
        }
        return r;
      },
      expected: 201,
      mutation: true,
      unprocessableMessage:
          'Sunucu bu açık onayı kabul etmedi. Kullanılabilir onay sürümünü kontrol edip durumu yenileyin.',
    );
  }

  Future<void> withdraw(String id) {
    LabJson.id(id);
    return _call(
      () => session.authorizedRequest(
        path: '/api/v1/consent-records/$id/withdraw',
        method: 'POST',
        profileContext: 'client',
      ),
      (v) {
        if (v != null) LabJson.invalid();
      },
      expected: 204,
      mutation: true,
    );
  }

  Future<DataSharingPermission> setPermission(
    String relationship,
    bool granted, {
    DataSharingPermission? current,
    String? consentId,
  }) {
    LabJson.id(relationship);
    if (consentId != null) LabJson.id(consentId);
    if (granted && consentId == null ||
        current != null &&
            (current.category != 'lab_reports' ||
                current.relationshipId != relationship)) {
      LabJson.invalid();
    }
    if (!granted && current == null) {
      throw const LabApiException('Geri çekilecek bir tahlil izni bulunmuyor.');
    }
    return _call(
      () => session.authorizedRequest(
        path: current == null
            ? '/api/v1/data-sharing-permissions'
            : '/api/v1/data-sharing-permissions/${current.id}',
        method: current == null ? 'POST' : 'PATCH',
        profileContext: 'client',
        payload: {
          if (current == null) ...{
            'relationshipId': relationship,
            'category': 'lab_reports',
          },
          'isGranted': granted,
          'consentRecordId': consentId,
        },
      ),
      (v) {
        final r = DietitianApi.parsePermission(v);
        if (r.relationshipId != relationship ||
            r.category != 'lab_reports' ||
            r.isGranted != granted ||
            r.consentRecordId != consentId ||
            current != null && r.id != current.id) {
          LabJson.invalid();
        }
        return r;
      },
      expected: current == null ? 201 : 200,
      mutation: true,
      unprocessableMessage: granted
          ? 'Kategori izni açılamadı. Güncel açık onayı ve tahlil paylaşım hizmetinin durumunu kontrol edin.'
          : 'Kategori izni geri alınamadı. Durumu yenileyip tekrar deneyin.',
    );
  }
}
