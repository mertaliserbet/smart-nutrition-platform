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
  bool _foreground = true, _away = false;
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
    if (mounted) setState(() {});
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    _controller?.setForeground(_foreground && !_away);
    if (_foreground && !_away) unawaited(_controller?.load());
  }

  Future<void> _route(Future<void> Function() open) async {
    if (!c.available || _away) return;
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
  Future<void> _sharing({String? reportId}) => _route(() async {
    final relationship = await showModalBottomSheet<RelationshipResponse>(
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
  });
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
                  OutlinedButton.icon(
                    onPressed: c.available && !_away ? () => _sharing() : null,
                    icon: const Icon(Icons.verified_user_outlined),
                    label: const Text('Tahlil izni ve açık onay'),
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
                  if (LabConsentPolicy.syntheticTestsEnabled)
                    const Text(
                      'YALNIZ SENTETİK TEST — gerçek sağlık verisi kullanmayın.',
                    ),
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
                          c.total == 0
                              ? 'Henüz yüklenmiş belge yok.'
                              : 'Bu kayıt sayfasında yüklenmiş belge yok. Diğer sayfaları kontrol edebilirsiniz.',
                        ),
                      ),
                    for (final row in c.rows) _card(row),
                    if (c.total > LabReportsApi.pageSize || c.page > 1) ...[
                      Text(
                        'Kayıt sayfası ${c.page} · Belge içermeyen uzman kayıtları listelenmez.',
                      ),
                      Wrap(
                        spacing: 8,
                        children: [
                          TextButton(
                            onPressed: c.available && c.page > 1
                                ? () => c.load(requestedPage: c.page - 1)
                                : null,
                            child: const Text('Önceki kayıtlar'),
                          ),
                          TextButton(
                            onPressed:
                                c.available &&
                                    c.page * LabReportsApi.pageSize < c.total
                                ? () => c.load(requestedPage: c.page + 1)
                                : null,
                            child: const Text('Sonraki kayıtlar'),
                          ),
                        ],
                      ),
                    ],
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
                  child: const Text('Paylaşımı yönet'),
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
