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
  int page = 1, total = 0;
  String? error, sharingError, message, deleting, pendingDelete;
  List<LabReportSummaryResponse> rows = [];
  RelationshipResponse? relationship;
  DataSharingPermission? permission;
  List<ConsentRecordResponse> consents = [];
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
    relationship = null;
    permission = null;
    ready = false;
    sharingReady = false;
    total = 0;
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

  Future<void> load({int? requestedPage}) async {
    if (!available) return;
    final target = requestedPage ?? page;
    final revision = ++_revision;
    loading = true;
    _clear();
    error = null;
    sharingError = null;
    _emit();
    try {
      final result = await api.list(page: target);
      if (!_current(revision)) return;
      page = target;
      total = result.totalCount;
      // The API also returns web-created manual reports. They have no original
      // document and are not mobile clinical records or document history entries.
      rows = result.items
          .where((r) => r.document != null)
          .toList(growable: false);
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
          for (final row in rows) {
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

  String sharingLabel(LabReportSummaryResponse row) {
    if (!sharingReady) return 'Paylaşım durumu doğrulanamadı.';
    if (relationship == null) {
      return 'Erişim kapalı: aktif diyetisyen bağlantısı yok.';
    }
    if (permission?.isGranted != true) {
      return 'Erişim kapalı: tahlil kategorisi izni yok.';
    }
    if (!consents.any((c) => c.id == permission?.consentRecordId && c.active)) {
      return 'Erişim kapalı: kategoriye bağlı açık onay yok veya geri çekilmiş.';
    }
    final share = shares[row.id];
    if (share == null) return 'Bu belgenin paylaşım durumu doğrulanamadı.';
    if (!share.granted) return 'Belge paylaşım seçimi kapalı.';
    if (row.document?.status != 'clean') {
      return 'Erişim kapalı: belge güvenlik kontrolünden geçmedi.';
    }
    return 'Belge paylaşım seçimi açık. Güncel erişim sunucuda doğrulanır.';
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
      await load(requestedPage: 1);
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
    if (authorized && pendingDelete == null) await load(requestedPage: 1);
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
