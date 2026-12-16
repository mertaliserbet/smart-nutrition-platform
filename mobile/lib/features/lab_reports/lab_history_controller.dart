import 'package:flutter/foundation.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_report_models.dart';
import 'lab_reports_api.dart';

class LabHistoryController extends ChangeNotifier {
  LabHistoryController(this.api, this.dietitians)
    : owner = api.session.user?.id {
    api.session.addListener(_ownerChanged);
  }
  final LabReportsApi api;
  final DietitianApi dietitians;
  final String? owner;
  bool _disposed = false, _expired = false, _foreground = true;
  int _revision = 0;
  bool loading = false, ready = false, sharingReady = false;
  bool reviewUpload = false;
  int _sourcePage = 0, _sourceTotal = 0;
  bool hasMore = false;
  String? error, sharingError, message, deleting, pendingDelete;
  List<LabReportSummaryResponse> rows = [];
  RelationshipResponse? relationship;
  DataSharingPermission? permission;
  List<ConsentRecordResponse> consents = [];
  String? policyVersion;
  Map<String, LabReportShareResponse> shares = {};
  bool get authorized =>
      !_disposed &&
      !_expired &&
      owner != null &&
      api.session.isAuthenticated &&
      api.session.user?.id == owner;
  bool get available =>
      authorized && _foreground && !loading && deleting == null;
  bool _current(int revision) =>
      authorized && _foreground && revision == _revision;
  void _emit() {
    if (!_disposed) notifyListeners();
  }

  void _clear() {
    rows = [];
    shares = {};
    consents = [];
    policyVersion = null;
    relationship = null;
    permission = null;
    ready = false;
    sharingReady = false;
    _sourcePage = 0;
    _sourceTotal = 0;
    hasMore = false;
  }

  void _ownerChanged() {
    if (!authorized) {
      _expired = true;
      ++_revision;
      _clear();
      reviewUpload = false;
      pendingDelete = null;
      message = null;
      error = null;
      _emit();
    }
  }

  void setForeground(bool value) {
    _foreground = value;
    if (!value) {
      ++_revision;
      _clear();
      loading = false;
    }
    _emit();
  }

  Future<void> load() => _load(append: false);
  Future<void> loadMore() => _load(append: true);
  Future<void> _load({required bool append}) async {
    if (!available) return;
    if (append && (!ready || !hasMore)) return;
    var target = append ? _sourcePage + 1 : 1;
    final previous = append ? rows : <LabReportSummaryResponse>[];
    final previousShares = append
        ? {...shares}
        : <String, LabReportShareResponse>{};
    int? sourceTotal = append ? _sourceTotal : null;
    final revision = ++_revision;
    loading = true;
    if (!append) _clear();
    ready = false;
    sharingReady = false;
    error = null;
    sharingError = null;
    _emit();
    try {
      final found = <LabReportSummaryResponse>[];
      // Bound each user action. Manual-only source pages are scanned without
      // presenting their total as a document total or declaring an empty history.
      for (var scanned = 0; scanned < 3; scanned++, target++) {
        final result = await api.list(page: target);
        if (!_current(revision)) return;
        sourceTotal ??= result.totalCount;
        if (sourceTotal != result.totalCount) {
          throw const LabApiException(
            'Liste değişti. Belge listesini yenileyin.',
          );
        }
        found.addAll(result.items.where((r) => r.document != null));
        _sourcePage = target;
        _sourceTotal = sourceTotal;
        hasMore = target * LabReportsApi.pageSize < sourceTotal;
        if (found.isNotEmpty || !hasMore) break;
      }
      final combined = [...previous, ...found];
      if (combined.map((r) => r.id).toSet().length != combined.length) {
        throw const LabApiException(
          'Liste değişti. Belge listesini yenileyin.',
        );
      }
      rows = List.unmodifiable(combined);
      shares = previousShares;
      ready = true;
      try {
        final active = await dietitians.relationships(status: 'active');
        if (!_current(revision)) return;
        relationship = active.items.firstOrNull;
        if (relationship != null) {
          final permissions = await dietitians.permissions(relationship!.id);
          if (!_current(revision)) return;
          permission = permissions
              .where((p) => p.category == 'lab_reports')
              .firstOrNull;
          final records = await api.consents(relationship!.id);
          if (!_current(revision)) return;
          consents = records;
          final capabilities = await api.capabilities();
          if (!_current(revision)) return;
          policyVersion = capabilities.policy?.version;
          for (final row in found) {
            try {
              final share = await api.sharing(row.id, relationship!.id);
              if (!_current(revision)) return;
              shares[row.id] = share;
            } catch (_) {
              if (!_current(revision)) return;
              sharingError = 'Bazı belge paylaşım durumları doğrulanamadı.';
            }
          }
        }
        sharingReady = true;
      } catch (_) {
        if (!_current(revision)) return;
        sharingError = 'Paylaşım durumu doğrulanamadı. Yenileyin.';
      }
    } catch (e) {
      if (_current(revision)) {
        _clear();
        error = e is LabApiException
            ? e.message
            : 'Belge geçmişi yüklenemedi. Yeniden deneyin.';
      }
    } finally {
      if (_current(revision)) {
        loading = false;
        _emit();
      }
    }
  }

  /// The relationship-wide consent bound to the lab_reports category.
  /// Bound to a consent for the current text; an older text no longer grants access.
  bool get sharingEnabled =>
      permission?.isGranted == true &&
      policyVersion != null &&
      consents.any(
        (c) =>
            c.id == permission?.consentRecordId &&
            c.active &&
            c.policyVersion == policyVersion,
      );

  /// True once a complete read shows an active dietitian but no consent yet.
  bool get needsConsent =>
      ready && sharingReady && relationship != null && !sharingEnabled;

  String sharingLabel(LabReportSummaryResponse row) {
    if (!sharingReady) return 'Paylaşım durumu doğrulanamadı.';
    if (relationship == null) {
      return 'Paylaşılmıyor: aktif diyetisyen bağlantısı yok.';
    }
    if (!sharingEnabled) {
      return 'Paylaşılmıyor: tahlil paylaşımına onay verilmedi.';
    }
    final share = shares[row.id];
    if (share == null) return 'Bu tahlilin paylaşım durumu doğrulanamadı.';
    if (!share.granted) return 'Diyetisyeninden gizlendi.';
    if (row.document?.status != 'clean') {
      return 'Güvenlik kontrolünden geçince diyetisyenin görebilir.';
    }
    return 'Diyetisyeninle paylaşılıyor.';
  }

  Future<void> remove(String id) async {
    if (!available || pendingDelete != null || !rows.any((r) => r.id == id)) {
      return;
    }
    deleting = id;
    error = null;
    message = null;
    _emit();
    try {
      await api.delete(id);
      if (!authorized) return;
      message =
          'Belge erişimi kapatıldı ve silme talebi kaydedildi. Kalıcı temizlik sunucuda yürütülür.';
      rows = rows.where((r) => r.id != id).toList(growable: false);
    } catch (e) {
      if (!authorized) return;
      if (e is LabApiException && e.uncertain) pendingDelete = id;
      error = pendingDelete == null
          ? e is LabApiException
                ? e.message
                : 'Belge silinemedi.'
          : 'Silme yanıtı alınamadı. Tekrar silmeden önce durumu kontrol edin.';
    } finally {
      if (!_disposed) {
        deleting = null;
        _emit();
      }
    }
    if (authorized && pendingDelete == null && error == null) {
      await load();
    }
  }

  Future<void> checkDeletion() async {
    if (!available || pendingDelete == null) return;
    final id = pendingDelete!;
    deleting = id;
    error = null;
    _emit();
    try {
      await api.get(id);
      if (authorized) {
        pendingDelete = null;
        message =
            'Belge kaydı hâlâ mevcut. İsterseniz silme işlemini yeniden açıkça başlatabilirsiniz.';
      }
    } catch (e) {
      if (authorized) {
        if (e is LabApiException && e.status == 404) {
          pendingDelete = null;
          message = 'Belge artık erişilebilir değil. Liste güncellendi.';
        } else {
          error = 'Silme sonucu doğrulanamadı. Durumu yeniden kontrol edin.';
        }
      }
    } finally {
      if (!_disposed) {
        deleting = null;
        _emit();
      }
    }
    if (authorized && pendingDelete == null) await load();
  }

  @override
  void dispose() {
    _disposed = true;
    ++_revision;
    _clear();
    api.session.removeListener(_ownerChanged);
    super.dispose();
  }
}

String labProcessingLabel(String? status) => switch (status) {
  null => 'İşlem başlatılmadı',
  'queued' => 'İşlem sırada',
  'processing' => 'İşlem sürüyor',
  'succeeded' => 'Belge işlemi tamamlandı',
  'failed' => 'Belge işlemi başarısız oldu',
  'cancelled' => 'Belge işlemi iptal edildi',
  _ => 'İşlem durumu bilinmiyor',
};
