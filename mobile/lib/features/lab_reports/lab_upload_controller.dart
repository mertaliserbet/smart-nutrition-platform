import 'package:flutter/foundation.dart';
import '../../core/network/document_upload.dart';
import '../auth/auth_session.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_document_picker.dart';
import 'lab_report_models.dart';
import 'lab_reports_api.dart';

class LabUploadController extends ChangeNotifier {
  LabUploadController(this.api, this.dietitians)
    : session = api.session,
      owner = api.session.user?.id {
    session.addListener(_ownerChanged);
  }
  final LabReportsApi api;
  final DietitianApi dietitians;
  final AuthSession session;
  final String? owner;
  LabSelectedDocument? document;
  LabReportSummaryResponse? uploaded;
  RelationshipResponse? relationship;
  bool loading = false, uploading = false, uncertain = false, ready = false;
  bool checkingCapabilities = false;
  LabReportCapabilities? capabilities;
  String? error, message, relationshipError;
  double progress = 0;
  String labName = '';
  DateTime? collectedDate;
  bool _disposed = false, _expired = false, _foreground = true;
  int _revision = 0;
  ApiDocumentUpload? _upload;
  bool get authorized =>
      !_disposed &&
      !_expired &&
      owner != null &&
      session.isAuthenticated &&
      session.user?.id == owner;
  bool get canEdit =>
      authorized && _foreground && !uploading && !uncertain && uploaded == null;
  bool get canUpload =>
      canEdit &&
      document != null &&
      capabilities?.canUpload == true &&
      !checkingCapabilities;
  bool _current(int r) => !_disposed && authorized && r == _revision;
  void _emit() {
    if (!_disposed) notifyListeners();
  }

  void _ownerChanged() {
    if (!authorized) {
      _expired = true;
      ++_revision;
      _upload?.cancel();
      document = null;
      uploaded = null;
      relationship = null;
      capabilities = null;
      labName = '';
      collectedDate = null;
      ready = false;
      error = 'Oturum değişti. Belge bilgileri gizlendi.';
      _emit();
    }
  }

  void setForeground(bool value) {
    _foreground = value;
    if (!value) capabilities = null;
    _emit();
  }

  Future<void> loadCapabilities() async {
    if (!authorized || !_foreground || checkingCapabilities || uploading) {
      return;
    }
    checkingCapabilities = true;
    capabilities = null;
    _emit();
    try {
      final current = await api.capabilities();
      if (authorized && _foreground) capabilities = current;
    } on LabApiException {
      // Keep upload disabled when the server is old or unavailable.
    } finally {
      if (authorized) {
        checkingCapabilities = false;
        _emit();
      }
    }
  }

  void select(LabSelectedDocument? value) {
    if (authorized && !uploading && !uncertain && uploaded == null) {
      document = value;
      error = null;
      message = null;
      _emit();
    }
  }

  void metadata({String? name, DateTime? date, bool clearDate = false}) {
    if (!canEdit) return;
    if (name != null) labName = name;
    if (date != null || clearDate) collectedDate = date;
    _emit();
  }

  Future<void> loadRelationship() async {
    if (!authorized || !_foreground || loading || uploading) return;
    loading = true;
    ready = false;
    relationship = null;
    relationshipError = null;
    _emit();
    try {
      final active = await dietitians.relationships(status: 'active');
      if (authorized) {
        relationship = active.items.firstOrNull;
        ready = true;
      }
    } catch (e) {
      if (authorized) {
        relationshipError = e is DietitianApiException
            ? e.message
            : 'Diyetisyen bağlantısı okunamadı.';
      }
    } finally {
      if (authorized) {
        loading = false;
        _emit();
      }
    }
  }

  Future<void> upload() async {
    if (!canUpload ||
        labName.runes.length > 200 ||
        labName.contains('\u0000')) {
      return;
    }
    final revision = ++_revision;
    final selected = document!;
    uploading = true;
    error = null;
    message = null;
    progress = 0;
    _emit();
    final date = collectedDate;
    _upload = ApiDocumentUpload(
      selected.bytes,
      selected.mediaType,
      labName: labName.trim().isEmpty ? null : labName.trim(),
      collectedDate: date == null
          ? null
          : '${date.year.toString().padLeft(4, '0')}-${date.month.toString().padLeft(2, '0')}-${date.day.toString().padLeft(2, '0')}',
      onProgress: (p) {
        if (_current(revision)) {
          progress = p;
          _emit();
        }
      },
    );
    try {
      final fresh = await api.capabilities();
      if (!_current(revision) || !_foreground) return;
      final previous = capabilities;
      capabilities = fresh;
      if (!fresh.canUpload || previous?.isSynthetic != fresh.isSynthetic) {
        throw const LabApiException(
          'Yükleme hizmetinin durumu değişti. Ekrandaki bilgileri kontrol edin.',
        );
      }
      final result = await api.upload(_upload!);
      if (_current(revision)) {
        uploaded = result;
        message =
            'Belgeniz yüklendi. Tahlil paylaşımın açıksa belge güvenlik kontrolünden geçince diyetisyeninle paylaşılır.';
      }
    } catch (e) {
      if (_current(revision)) {
        uncertain = e is LabApiException && e.uncertain;
        error = uncertain
            ? 'Yüklemenin sonucu doğrulanamadı. Aynı belgeyi tekrar göndermeyin; kayıtlarınızı kontrol edin.'
            : e is LabApiException
            ? e.message
            : 'Belge yüklenemedi. Yeniden deneyin.';
      }
    } finally {
      _upload = null;
      if (_current(revision)) {
        uploading = false;
        _emit();
      }
    }
  }

  Future<void> refreshUploaded() async {
    if (!authorized ||
        !_foreground ||
        loading ||
        uploading ||
        uploaded == null) {
      return;
    }
    final revision = ++_revision;
    loading = true;
    error = null;
    _emit();
    try {
      final result = await api.get(uploaded!.id);
      if (_current(revision)) uploaded = result;
    } catch (e) {
      if (_current(revision)) {
        error = e is LabApiException ? e.message : 'Belge kontrol edilemedi.';
      }
    } finally {
      if (_current(revision)) {
        loading = false;
        _emit();
      }
    }
  }

  @override
  void dispose() {
    _disposed = true;
    ++_revision;
    _upload?.cancel();
    session.removeListener(_ownerChanged);
    document = null;
    super.dispose();
  }
}
