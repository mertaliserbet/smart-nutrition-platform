import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import '../auth/auth_session.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_document_picker.dart';
import 'lab_document_viewer_page.dart';
import 'lab_history_controller.dart';
import 'lab_report_models.dart';
import 'lab_reports_api.dart';
import 'lab_reports_page.dart';
import 'lab_relationship_sheet.dart';
import 'lab_sharing_sheet.dart';

class LabReportHistoryPage extends StatefulWidget {
  const LabReportHistoryPage({
    this.api,
    this.dietitianApi,
    this.controller,
    this.picker,
    super.key,
  });
  final LabReportsApi? api;
  final DietitianApi? dietitianApi;
  final LabHistoryController? controller;
  final LabDocumentPicker? picker;
  @override
  State<LabReportHistoryPage> createState() => _LabReportHistoryPageState();
}

class _LabReportHistoryPageState extends State<LabReportHistoryPage>
    with WidgetsBindingObserver {
  LabHistoryController? _controller;
  bool _foreground = true, _away = false, _prompted = false;
  LabHistoryController get c => _controller!;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final session =
        widget.api?.session ??
        widget.controller?.api.session ??
        AuthSessionScope.maybeOf(context);
    if (_controller == null && session != null) {
      _controller =
          widget.controller ??
          LabHistoryController(
            widget.api ?? LabReportsApi(session),
            widget.dietitianApi ?? DietitianApi(session),
          );
      c.addListener(_changed);
      unawaited(c.load());
    }
  }

  void _changed() {
    if (!mounted) return;
    setState(() {});
    // Ask once per visit, as soon as a complete read shows an active dietitian
    // without consent. Declining leaves the page usable; the card offers it again.
    if (!_prompted && c.needsConsent && !c.loading && _canManageConsent) {
      _prompted = true;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted && c.needsConsent) unawaited(_sharing());
      });
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    _controller?.setForeground(_foreground && !_away);
    if (_foreground && !_away) unawaited(_controller?.load());
  }

  bool get _canManageConsent =>
      c.authorized && _foreground && !_away && c.deleting == null;

  Future<void> _route(
    Future<void> Function() open, {
    bool needsDocumentHistory = true,
  }) async {
    if (!_canManageConsent || (needsDocumentHistory && !c.available)) return;
    _away = true;
    c.setForeground(false);
    try {
      await open();
    } finally {
      if (mounted) {
        _away = false;
        c.setForeground(_foreground);
        if (c.authorized && _foreground) await c.load();
      }
    }
  }

  Future<void> _upload() => _route(() async {
    final result = await Navigator.of(context).push<String>(
      MaterialPageRoute(
        builder: (_) => LabReportsPage(
          api: c.api,
          dietitianApi: c.dietitians,
          picker: widget.picker,
        ),
      ),
    );
    if (result == 'review_history' && c.authorized) c.reviewUpload = true;
  });
  Future<void> _sharing({String? reportId}) {
    // Read before _route: leaving the foreground clears the history state.
    final known = c.relationship;
    return _openSharing(known, reportId: reportId);
  }

  Future<void> _openSharing(
    RelationshipResponse? known, {
    String? reportId,
  }) => _route(() async {
    // The active dietitian is known from the last read; ended relationships are
    // still reachable through the chooser so their consent can be withdrawn.
    final relationship =
        known ??
        await showModalBottomSheet<RelationshipResponse>(
          context: context,
          isScrollControlled: true,
          useSafeArea: true,
          builder: (_) => LabRelationshipSheet(api: c.dietitians),
        );
    if (!mounted || !c.authorized || !_foreground || relationship == null) {
      return;
    }
    await openLabSharing(
      context,
      api: c.api,
      dietitians: c.dietitians,
      relationship: relationship,
      reportId: reportId,
    );
  }, needsDocumentHistory: reportId != null);
  Future<void> _remove(LabReportSummaryResponse row) async {
    if (!c.available || c.pendingDelete != null) return;
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('Belgeyi sil'),
        content: const SingleChildScrollView(
          child: Text(
            'Bu belgenin erişimi ve paylaşımı kapatılıp silme talebi kaydedilecek. Kalıcı temizlik sunucuda ayrıca yürütülür. Devam edilsin mi?',
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(dialogContext, false),
            child: const Text('Vazgeç'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(dialogContext, true),
            child: const Text('Belgeyi sil'),
          ),
        ],
      ),
    );
    if (mounted && _foreground && confirmed == true) await c.remove(row.id);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _controller?.removeListener(_changed);
    _controller?.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: const Text('Tahlillerim')),
    body: _controller == null
        ? const Center(child: Text('Devam etmek için giriş yapın.'))
        : !c.authorized || !_foreground
        ? const Center(
            child: Text('Belge geçmişi gizlendi. Oturumunuzu kontrol edin.'),
          )
        : Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(
                maxWidth: AppTokens.contentMaxWidth,
              ),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  FilledButton.icon(
                    onPressed: c.available && !_away && !c.reviewUpload
                        ? _upload
                        : null,
                    icon: const Icon(Icons.upload_file),
                    label: const Text('Yeni belge yükle'),
                  ),
                  const SizedBox(height: 8),
                  Card(
                    child: ListTile(
                      leading: const Icon(Icons.verified_user_outlined),
                      title: Text(
                        !c.sharingReady
                            ? 'Tahlil paylaşımı'
                            : c.sharingEnabled
                            ? 'Tahlillerin diyetisyeninle paylaşılıyor'
                            : 'Tahlil paylaşımı kapalı',
                      ),
                      subtitle: Text(
                        c.sharingEnabled
                            ? 'İstediğin tahlili gizleyebilir veya onayı geri çekebilirsin.'
                            : 'Tek bir açık onayla bütün tahlillerini paylaşabilirsin.',
                      ),
                      trailing: TextButton(
                        onPressed: _canManageConsent ? () => _sharing() : null,
                        child: Text(c.sharingEnabled ? 'Yönet' : 'Onay ver'),
                      ),
                    ),
                  ),
                  if (c.reviewUpload) ...[
                    const Text(
                      'Önceki yüklemenin yanıtı alınamadı. Belge adı, türü, tarihi ve orijinalini kontrol edin. Benzer kayıt içerik eşleşmesini kanıtlamaz; otomatik yeniden yükleme yapılmadı.',
                    ),
                    TextButton(
                      onPressed: c.available
                          ? () => setState(() => c.reviewUpload = false)
                          : null,
                      child: const Text('Kayıtları kontrol ettim'),
                    ),
                  ],
                  if (c.loading)
                    const LinearProgressIndicator(
                      semanticsLabel: 'Belge geçmişi yükleniyor',
                    ),
                  if (c.message != null)
                    Semantics(liveRegion: true, child: Text(c.message!)),
                  if (c.error != null)
                    Text(
                      c.error!,
                      style: TextStyle(
                        color: Theme.of(context).colorScheme.error,
                      ),
                    ),
                  if (c.sharingError != null) Text(c.sharingError!),
                  TextButton.icon(
                    onPressed: c.available && !_away ? () => c.load() : null,
                    icon: const Icon(Icons.refresh),
                    label: const Text('Belge listesini yenile'),
                  ),
                  if (c.pendingDelete != null)
                    OutlinedButton(
                      onPressed: c.available ? c.checkDeletion : null,
                      child: const Text('Silme sonucunu kontrol et'),
                    ),
                  if (c.ready) ...[
                    if (c.rows.isEmpty)
                      Padding(
                        padding: const EdgeInsets.symmetric(vertical: 24),
                        child: Text(
                          c.hasMore
                              ? 'Taranan kayıtlarda henüz belge bulunmadı. Daha fazla belge arayabilirsiniz.'
                              : 'Henüz yüklenmiş belge yok.',
                        ),
                      ),
                    for (final row in c.rows) _card(row),
                    Text('Görüntülenen belge: ${c.rows.length}'),
                    if (c.hasMore)
                      TextButton(
                        onPressed: c.available ? c.loadMore : null,
                        child: const Text('Daha fazla belge ara'),
                      ),
                  ],
                ],
              ),
            ),
          ),
  );
  Widget _card(LabReportSummaryResponse row) {
    final doc = row.document!, date = row.createdAt.toLocal();
    final mime = switch (doc.mediaType) {
      'application/pdf' => 'PDF',
      'image/png' => 'PNG',
      _ => 'JPEG',
    };
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              doc.name,
              style: Theme.of(context).textTheme.titleMedium,
              maxLines: 3,
              overflow: TextOverflow.ellipsis,
            ),
            Text(
              'Yüklenme: ${date.day.toString().padLeft(2, '0')}.${date.month.toString().padLeft(2, '0')}.${date.year} ${date.hour.toString().padLeft(2, '0')}:${date.minute.toString().padLeft(2, '0')}',
            ),
            Text(
              '$mime · ${(doc.size / 1024 / 1024).toStringAsFixed(2)} MiB${doc.pageCount == null ? '' : ' · ${doc.pageCount} sayfa'}',
            ),
            Text(switch (doc.status) {
              'clean' => 'Belge güvenlik kontrolünden geçti',
              'quarantined' => 'Belge güvenlik kontrolünde',
              'rejected' => 'Belge güvenlik kontrolünde reddedildi',
              _ => 'Belge erişime kapalı',
            }),
            Text(labProcessingLabel(row.processingStatus)),
            Text(c.sharingLabel(row)),
            Wrap(
              spacing: 8,
              children: [
                TextButton(
                  onPressed: c.available && doc.status == 'clean'
                      ? () => _route(() async {
                          await Navigator.of(context).push<void>(
                            MaterialPageRoute(
                              builder: (_) => LabDocumentViewerPage(
                                api: c.api,
                                reportId: row.id,
                              ),
                            ),
                          );
                        })
                      : null,
                  child: const Text('Orijinal belgeyi aç'),
                ),
                TextButton(
                  onPressed: c.available
                      ? () => _sharing(reportId: row.id)
                      : null,
                  child: const Text('Gizle / paylaş'),
                ),
                TextButton(
                  onPressed: c.available && c.pendingDelete == null
                      ? () => _remove(row)
                      : null,
                  child: const Text('Belgeyi sil'),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}
