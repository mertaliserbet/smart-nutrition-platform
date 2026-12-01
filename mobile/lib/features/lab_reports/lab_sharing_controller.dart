import 'package:flutter/foundation.dart';
import '../auth/auth_session.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_report_models.dart';
import 'lab_reports_api.dart';

class LabSharingController extends ChangeNotifier {
  LabSharingController(
    this.api,
    this.dietitians,
    this.relationship, {
    this.reportId,
  }) : session = api.session,
       owner = api.session.user?.id {
    session.addListener(_ownerChanged);
  }
  final LabReportsApi api;
  final DietitianApi dietitians;
  final RelationshipResponse relationship;
  final String? reportId;
  final AuthSession session;
  final String? owner;
  bool busy = false,
      ready = false,
      activeRelationship = false,
      policyReviewed = false,
      documentReviewed = false;
  bool _disposed = false, _expired = false, _foreground = true;
  String? error, message, _pendingAction, _pendingConsent;
  bool? _pendingGranted;
  int _revision = 0;
  DataSharingPermission? permission;
  List<ConsentRecordResponse> consents = [];
  LabReportShareResponse? share;
  LabReportSummaryResponse? report;
  bool get authorized =>
      !_disposed &&
      !_expired &&
      owner != null &&
      session.isAuthenticated &&
      session.user?.id == owner;
  bool get uncertain => _pendingAction != null;
  bool get available =>
      authorized && _foreground && !busy && ready && !uncertain;
  ConsentRecordResponse? get consent {
    final linked = consents
        .where((c) => c.id == permission?.consentRecordId && c.active)
        .firstOrNull;
    return linked ?? consents.where((c) => c.active).firstOrNull;
  }

  ConsentRecordResponse? get manualConsent => consents
      .where(
        (c) => c.active && c.policyVersion == LabConsentPolicy.syntheticVersion,
      )
      .firstOrNull;

  String get accessLabel {
    if (!ready) return 'Erişim durumu doğrulanmadı.';
    if (!activeRelationship) {
      return 'Diyetisyen erişimi kapalı: ilişki aktif değil.';
    }
    if (permission?.isGranted != true) {
      return 'Diyetisyen erişimi kapalı: tahlil kategorisi izni yok.';
    }
    if (!consents.any((c) => c.active && c.id == permission?.consentRecordId)) {
      return 'Diyetisyen erişimi kapalı: kategoriye bağlı açık onay yok veya geri çekilmiş.';
    }
    if (reportId != null && share?.granted != true) {
      return 'Bu belgenin paylaşım seçimi kapalı.';
    }
    if (reportId != null &&
        report?.document != null &&
        report!.document!.status != 'clean') {
      return 'Diyetisyen erişimi kapalı: belge güvenlik kontrolünden geçmedi.';
    }
    return 'Paylaşım koşulları kayıtlarda mevcut. Güncel erişim sunucuda doğrulanır.';
  }

  bool get canCreateConsent =>
      available &&
      activeRelationship &&
      LabConsentPolicy.syntheticTestsEnabled &&
      policyReviewed &&
      manualConsent == null;
  bool get canGrantPermission =>
      available &&
      activeRelationship &&
      LabConsentPolicy.syntheticTestsEnabled &&
      manualConsent != null &&
      (permission?.isGranted != true ||
          permission?.consentRecordId != manualConsent?.id);
  bool get canShare =>
      available &&
      LabConsentPolicy.syntheticTestsEnabled &&
      activeRelationship &&
      permission?.isGranted == true &&
      (consent?.policyVersion == LabConsentPolicy.syntheticVersion ||
          consent?.policyVersion == LabConsentPolicy.legacySyntheticVersion) &&
      consent?.id == permission?.consentRecordId &&
      report != null &&
      (report!.document == null || report!.document!.status == 'clean') &&
      documentReviewed;
  bool _current(int rev) => !_disposed && authorized && rev == _revision;
  void _emit() {
    if (!_disposed) notifyListeners();
  }

  void _ownerChanged() {
    if (!authorized) {
      _expired = true;
      ++_revision;
      ready = false;
      permission = null;
      consents = [];
      share = null;
      report = null;
      policyReviewed = false;
      documentReviewed = false;
      error = 'Oturum değişti. Bilgileri yeniden açın.';
      _emit();
    }
  }

  void setForeground(bool value) {
    _foreground = value;
    if (!value) {
      policyReviewed = false;
      documentReviewed = false;
      ready = false;
    }
    _emit();
  }

  void reviewPolicy(bool value) {
    if (available) {
      policyReviewed = value;
      _emit();
    }
  }

  void reviewDocument(bool value) {
    if (available) {
      documentReviewed = value;
      _emit();
    }
  }

  Future<void> _requireActive() async {
    final active = await dietitians.relationships(status: 'active');
    if (active.items.length != 1 ||
        active.totalCount != 1 ||
        active.items.single.id != relationship.id) {
      throw const LabApiException(
        'Diyetisyen bağlantınız değişti. Durumu yenileyin.',
        status: 409,
      );
    }
  }

  Future<void> load() async {
    if (!authorized || !_foreground || busy) return;
    final revision = ++_revision;
    busy = true;
    ready = false;
    policyReviewed = false;
    documentReviewed = false;
    error = null;
    _emit();
    try {
      final active = await dietitians.relationships(status: 'active');
      if (!_current(revision) || !_foreground) return;
      activeRelationship = active.items.any((r) => r.id == relationship.id);
      final permissions = await dietitians.permissions(relationship.id);
      if (!_current(revision) || !_foreground) return;
      permission = permissions
          .where((p) => p.category == 'lab_reports')
          .firstOrNull;
      final records = await api.consents(relationship.id);
      if (!_current(revision) || !_foreground) return;
      consents = records;
      if (reportId != null) {
        final document = await api.get(reportId!);
        if (!_current(revision) || !_foreground) return;
        report = document;
        final sharing = await api.sharing(reportId!, relationship.id);
        if (!_current(revision) || !_foreground) return;
        share = sharing;
      }
      ready = true;
      final resolved = switch (_pendingAction) {
        'consent' => manualConsent != null,
        'permission' => permission?.isGranted == _pendingGranted,
        'share' => share?.granted == _pendingGranted,
        'withdraw' => consents.any((c) => c.id == _pendingConsent && !c.active),
        _ => true,
      };
      if (_pendingAction != null) {
        // A complete, owned, fresh read resolves the local lock even when the
        // requested change is absent (or has since changed on another device).
        // It does not prove whether the earlier mutation ever committed.
        message = resolved
            ? 'Güncel sunucu durumu önceki istekteki seçimle uyumlu. Ekrandaki izin ve onay durumunu kontrol edin.'
            : 'Güncel sunucu durumu alındı; önceki işlem doğrulanmadı. Ekrandaki durum geçerlidir. İşlem otomatik tekrarlanmadı.';
        _pendingAction = null;
        _pendingGranted = null;
        _pendingConsent = null;
      }
    } catch (e) {
      if (_current(revision)) error = _message(e);
    } finally {
      if (_current(revision)) {
        busy = false;
        _emit();
      }
    }
  }

  Future<void> _mutate(
    String action,
    Future<void> Function(int rev) operation,
    String success, {
    bool? granted,
    String? consentId,
  }) async {
    if (!available) return;
    final revision = ++_revision;
    busy = true;
    error = null;
    message = null;
    _emit();
    try {
      await operation(revision);
      if (!_current(revision)) return;
      if (_foreground) {
        message = success;
      } else {
        ready = false;
      }
    } catch (e) {
      if (_current(revision)) {
        error = _message(e);
        ready = false;
        if (e is LabApiException && e.uncertain) {
          _pendingAction = action;
          _pendingGranted = granted;
          _pendingConsent = consentId;
        }
      }
    } finally {
      if (_current(revision)) {
        busy = false;
        policyReviewed = false;
        documentReviewed = false;
        _emit();
      }
    }
  }

  Future<void> createConsent() async {
    if (!canCreateConsent) return;
    await _mutate(
      'consent',
      (r) async {
        await _requireActive();
        if (!_current(r) || !_foreground) return;
        // Another device may already have accepted the same policy. Do not create
        // a duplicate merely because the earlier metadata snapshot was stale.
        final fresh = await api.consents(relationship.id);
        if (!_current(r) || !_foreground) return;
        consents = fresh;
        if (manualConsent != null) return;
        final created = await api.consent(relationship.id);
        if (_current(r)) consents = [created, ...consents];
      },
      'Açık onay kaydedildi. Kategori ve belge paylaşımı ayrıca seçilir.',
    );
  }

  Future<void> grantPermission() async {
    if (!canGrantPermission) return;
    final selected = manualConsent!;
    await _mutate(
      'permission',
      (r) async {
        await _requireActive();
        if (!_current(r) || !_foreground) return;
        final fresh = await dietitians.permissions(relationship.id);
        if (!_current(r) || !_foreground) return;
        final current = fresh
            .where((p) => p.category == 'lab_reports')
            .firstOrNull;
        final updated = await api.setPermission(
          relationship.id,
          true,
          current: current,
          consentId: selected.id,
        );
        if (_current(r)) permission = updated;
      },
      'Tahlil kategorisi izni açıldı. Belge seçimi ayrıca onaylanmalıdır.',
      granted: true,
    );
  }

  Future<void> revokePermission() async {
    if (!available || permission?.isGranted != true) return;
    final current = permission!;
    await _mutate(
      'permission',
      (r) async {
        final updated = await api.setPermission(
          relationship.id,
          false,
          current: current,
        );
        if (_current(r)) permission = updated;
      },
      'Tahlil kategorisi izni geri alındı. Diyetisyenin yeni erişimi kapatıldı.',
      granted: false,
    );
  }

  Future<void> withdrawConsent({String? consentId}) async {
    final selected = consentId == null
        ? consent
        : consents.where((c) => c.id == consentId && c.active).firstOrNull;
    if (!available || selected == null) return;
    await _mutate(
      'withdraw',
      (r) async {
        await api.withdraw(selected.id);
        if (!_current(r) || !_foreground) return;
        final fresh = await dietitians.permissions(relationship.id);
        if (!_current(r) || !_foreground) return;
        permission = fresh
            .where((p) => p.category == 'lab_reports')
            .firstOrNull;
        final records = await api.consents(relationship.id);
        if (_current(r)) consents = records;
      },
      'Seçili açık onay geri çekildi. Bu onaya bağlı tahlil izni sunucuda kapatılır.',
      consentId: selected.id,
    );
  }

  Future<void> setDocumentSharing(bool value) async {
    if (!available || reportId == null || value && !canShare) return;
    await _mutate(
      'share',
      (r) async {
        if (value) {
          await _requireActive();
          if (!_current(r) || !_foreground) return;
        }
        final result = await api.setSharing(reportId!, relationship.id, value);
        if (_current(r)) share = result;
      },
      value
          ? 'Bu belge için paylaşım seçimi kaydedildi.'
          : 'Bu belgenin paylaşımı kapatıldı.',
      granted: value,
    );
  }

  String _message(Object e) => e is LabApiException
      ? e.message
      : e is DietitianApiException
      ? e.message
      : 'Paylaşım durumu doğrulanamadı. Yeniden yükleyin.';
  @override
  void dispose() {
    _disposed = true;
    ++_revision;
    session.removeListener(_ownerChanged);
    consents = [];
    report = null;
    super.dispose();
  }
}
