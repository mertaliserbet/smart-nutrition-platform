import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import '../auth/auth_session.dart';
import '../dietitians/dietitian_api.dart';
import 'lab_document_picker.dart';
import 'lab_reports_api.dart';
import 'lab_sharing_sheet.dart';
import 'lab_upload_controller.dart';

class LabReportsPage extends StatefulWidget {
  const LabReportsPage({
    this.api,
    this.dietitianApi,
    this.picker,
    this.controller,
    super.key,
  });
  final LabReportsApi? api;
  final DietitianApi? dietitianApi;
  final LabDocumentPicker? picker;
  final LabUploadController? controller;
  @override
  State<LabReportsPage> createState() => _LabReportsPageState();
}

class _LabReportsPageState extends State<LabReportsPage>
    with WidgetsBindingObserver {
  late final LabDocumentPicker _picker = widget.picker ?? LabDocumentPicker();
  final _name = TextEditingController();
  final _form = GlobalKey<FormState>();
  LabUploadController? _controller;
  bool _foreground = true, _selecting = false, _rendering = false;
  String? _selectionError;
  int _page = 1, _selectionRevision = 0;
  ImageProvider? _preview;
  LabSelectedDocument? _shown;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    unawaited(_discardLost());
  }

  Future<void> _discardLost() async {
    try {
      await _picker.discardLostSelection();
    } catch (_) {
      /* A previous session never restores a document. */
    }
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final session =
        AuthSessionScope.maybeOf(context) ??
        widget.api?.session ??
        widget.controller?.session;
    if (_controller == null && session != null) {
      _controller =
          widget.controller ??
          LabUploadController(
            widget.api ?? LabReportsApi(session),
            widget.dietitianApi ?? DietitianApi(session),
          );
      _controller!.addListener(_changed);
      unawaited(_controller!.loadRelationship());
      unawaited(_controller!.loadCapabilities());
    }
  }

  void _changed() {
    if (!mounted) return;
    final c = _controller!;
    if (!c.authorized) {
      _name.clear();
      ++_selectionRevision;
    }
    if (!identical(c.document, _shown)) {
      final old = _preview;
      if (old != null) unawaited(old.evict());
      _shown = c.document;
      _page = 1;
      _preview = c.document == null ? null : MemoryImage(c.document!.preview);
    }
    setState(() {});
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    _controller?.setForeground(_foreground);
    if (_foreground && _controller?.uploading != true) {
      unawaited(_controller?.loadRelationship());
      unawaited(_controller?.loadCapabilities());
    }
  }

  @override
  void dispose() {
    ++_selectionRevision;
    WidgetsBinding.instance.removeObserver(this);
    _controller?.removeListener(_changed);
    _controller?.dispose();
    if (_preview != null) unawaited(_preview!.evict());
    _name.dispose();
    super.dispose();
  }

  Future<void> _pick(LabDocumentSource source) async {
    final c = _controller;
    if (c == null || !c.canEdit || _selecting || _rendering) return;
    final revision = ++_selectionRevision;
    setState(() {
      _selecting = true;
      _selectionError = null;
    });
    try {
      final selected = await _picker.pick(source);
      if (mounted &&
          revision == _selectionRevision &&
          c.authorized &&
          selected != null) {
        c.select(selected);
      }
    } catch (e) {
      if (mounted && revision == _selectionRevision && c.authorized) {
        setState(
          () => _selectionError = e is LabDocumentException
              ? e.message
              : 'Belge seçilemedi.',
        );
      }
    } finally {
      if (mounted) setState(() => _selecting = false);
    }
  }

  Future<void> _render(int page) async {
    final c = _controller!;
    final document = c.document;
    if (document == null ||
        document.mediaType != 'application/pdf' ||
        _rendering ||
        _selecting ||
        page < 1 ||
        page > document.pages) {
      return;
    }
    final revision = ++_selectionRevision;
    setState(() => _rendering = true);
    try {
      final result = await _picker.pdf.read(document.bytes, page: page);
      if (mounted && c.authorized && revision == _selectionRevision) {
        final old = _preview;
        if (old != null) unawaited(old.evict());
        setState(() {
          _preview = MemoryImage(result.preview);
          _page = page;
        });
      }
    } catch (e) {
      if (mounted && c.authorized && revision == _selectionRevision) {
        setState(
          () => _selectionError = e is LabDocumentException
              ? e.message
              : 'PDF sayfası önizlenemedi.',
        );
      }
    } finally {
      if (mounted) setState(() => _rendering = false);
    }
  }

  Future<void> _date() async {
    final c = _controller!;
    final date = await showDatePicker(
      context: context,
      initialDate: c.collectedDate ?? DateTime.now(),
      firstDate: DateTime(1900),
      lastDate: DateTime(2100),
    );
    if (mounted && c.canEdit && date != null) c.metadata(date: date);
  }

  Future<void> _share({bool document = false}) async {
    final c = _controller!;
    final relationship = c.relationship;
    if (!c.authorized || relationship == null || c.uploading) return;
    await openLabSharing(
      context,
      api: c.api,
      dietitians: c.dietitians,
      relationship: relationship,
      reportId: document ? c.uploaded?.id : null,
    );
    if (mounted && c.authorized) await c.loadRelationship();
  }

  @override
  Widget build(BuildContext context) {
    final c = _controller;
    final enabled = c?.canEdit == true && !_selecting && !_rendering;
    return PopScope(
      canPop: c?.uploading != true,
      child: Scaffold(
        appBar: AppBar(title: const Text('Tahlillerim')),
        body: c == null
            ? const Center(child: Text('Devam etmek için giriş yapın.'))
            : !_foreground || !c.authorized
            ? const Center(
                child: Text(
                  'Belge ve paylaşım bilgileri gizlendi. Oturumunuzu kontrol edin.',
                ),
              )
            : Center(
                child: ConstrainedBox(
                  constraints: const BoxConstraints(
                    maxWidth: AppTokens.contentMaxWidth,
                  ),
                  child: Form(
                    key: _form,
                    child: ListView(
                      padding: const EdgeInsets.all(16),
                      children: [
                        if (c.capabilities?.isSynthetic == true)
                          const Text(
                            'YALNIZ SENTETİK TEST — gerçek sağlık verisi kullanmayın. Belge yüklemek paylaşımı açmaz.',
                          )
                        else if (c.capabilities?.canUpload == true)
                          const Text('Belge yüklemek paylaşımı açmaz.')
                        else if (c.checkingCapabilities)
                          const Text('Yükleme hizmeti kontrol ediliyor…')
                        else ...[
                          const Text(
                            'Belge yükleme şu anda kullanılamıyor. Seçtiğiniz belgeyi bu ekranda önizleyebilirsiniz.',
                          ),
                          TextButton(
                            onPressed: c.loadCapabilities,
                            child: const Text('Yükleme durumunu yenile'),
                          ),
                        ],
                        const SizedBox(height: 16),
                        Text(
                          !c.ready
                              ? 'Diyetisyen bağlantısı henüz doğrulanmadı.'
                              : c.relationship == null
                              ? 'Aktif diyetisyen bağlantısı bulunmuyor. Paylaşım için aktif bir bağlantı gerekir.'
                              : 'Aktif diyetisyen bağlantınız var. Tahlil izni ve açık onay diğer paylaşım kategorilerinden bağımsızdır.',
                        ),
                        OutlinedButton.icon(
                          onPressed:
                              !c.loading &&
                                  !c.uploading &&
                                  c.relationship != null
                              ? () => _share()
                              : null,
                          icon: const Icon(Icons.verified_user_outlined),
                          label: const Text('Paylaşım izni ve açık onay'),
                        ),
                        if (c.loading)
                          LinearProgressIndicator(
                            semanticsLabel: c.ready
                                ? 'Belgenin güvenlik durumu kontrol ediliyor'
                                : 'Diyetisyen bağlantısı kontrol ediliyor',
                          ),
                        if (c.relationshipError != null)
                          Text(c.relationshipError!),
                        Wrap(
                          spacing: 8,
                          children: [
                            OutlinedButton.icon(
                              onPressed: enabled
                                  ? () => _pick(LabDocumentSource.camera)
                                  : null,
                              icon: const Icon(Icons.camera_alt_outlined),
                              label: const Text('Fotoğraf çek'),
                            ),
                            OutlinedButton.icon(
                              onPressed: enabled
                                  ? () => _pick(LabDocumentSource.gallery)
                                  : null,
                              icon: const Icon(Icons.photo_library_outlined),
                              label: const Text('Galeriden seç'),
                            ),
                            OutlinedButton.icon(
                              onPressed: enabled
                                  ? () => _pick(LabDocumentSource.pdf)
                                  : null,
                              icon: const Icon(Icons.picture_as_pdf_outlined),
                              label: const Text('PDF seç'),
                            ),
                          ],
                        ),
                        const Text(
                          'PDF, JPEG veya PNG · En fazla 20 MiB · PDF en fazla 20 sayfa · Görüntü en fazla 40 MP',
                        ),
                        if (_selecting || _rendering)
                          const LinearProgressIndicator(
                            semanticsLabel: 'Belge önizlemesi hazırlanıyor',
                          ),
                        if (_selectionError != null)
                          Text(
                            _selectionError!,
                            style: TextStyle(
                              color: Theme.of(context).colorScheme.error,
                            ),
                          ),
                        if (c.document != null) ...[
                          const SizedBox(height: 12),
                          Text(
                            c.document!.name,
                            maxLines: 2,
                            overflow: TextOverflow.ellipsis,
                          ),
                          Text(
                            '${(c.document!.bytes.length / 1024 / 1024).toStringAsFixed(2)} MiB · ${c.document!.pages} sayfa',
                          ),
                          if (_preview != null)
                            SizedBox(
                              height: 280,
                              child: InteractiveViewer(
                                child: Image(
                                  image: _preview!,
                                  fit: BoxFit.contain,
                                  semanticLabel:
                                      'Seçilen tahlil belgesi önizlemesi',
                                  errorBuilder: (_, e, s) =>
                                      const Text('Önizleme gösterilemiyor.'),
                                ),
                              ),
                            ),
                          if (c.document!.mediaType == 'application/pdf')
                            Row(
                              mainAxisAlignment: MainAxisAlignment.spaceBetween,
                              children: [
                                IconButton(
                                  tooltip: 'Önceki PDF sayfası',
                                  onPressed:
                                      !c.uploading && !_rendering && _page > 1
                                      ? () => _render(_page - 1)
                                      : null,
                                  icon: const Icon(Icons.chevron_left),
                                ),
                                Expanded(
                                  child: Text(
                                    'Sayfa $_page / ${c.document!.pages}',
                                    textAlign: TextAlign.center,
                                  ),
                                ),
                                IconButton(
                                  tooltip: 'Sonraki PDF sayfası',
                                  onPressed:
                                      !c.uploading &&
                                          !_rendering &&
                                          _page < c.document!.pages
                                      ? () => _render(_page + 1)
                                      : null,
                                  icon: const Icon(Icons.chevron_right),
                                ),
                              ],
                            ),
                          TextButton.icon(
                            onPressed: enabled
                                ? () {
                                    ++_selectionRevision;
                                    c.select(null);
                                  }
                                : null,
                            icon: const Icon(Icons.delete_outline),
                            label: const Text('Seçilen belgeyi kaldır'),
                          ),
                          if (c.uploaded == null) ...[
                            TextFormField(
                              controller: _name,
                              enabled: enabled,
                              maxLength: 200,
                              decoration: const InputDecoration(
                                labelText: 'Laboratuvar adı (isteğe bağlı)',
                              ),
                              onChanged: (v) => c.metadata(name: v),
                              validator: (v) =>
                                  v != null &&
                                      (v.runes.length > 200 ||
                                          v.contains('\u0000'))
                                  ? 'Laboratuvar adı geçersiz.'
                                  : null,
                            ),
                            Wrap(
                              spacing: 8,
                              children: [
                                TextButton.icon(
                                  onPressed: enabled ? _date : null,
                                  icon: const Icon(Icons.calendar_today),
                                  label: Text(
                                    c.collectedDate == null
                                        ? 'Tahlil tarihi ekle (isteğe bağlı)'
                                        : '${c.collectedDate!.day}.${c.collectedDate!.month}.${c.collectedDate!.year}',
                                  ),
                                ),
                                if (c.collectedDate != null)
                                  TextButton(
                                    onPressed: enabled
                                        ? () => c.metadata(clearDate: true)
                                        : null,
                                    child: const Text('Tarihi kaldır'),
                                  ),
                              ],
                            ),
                            FilledButton(
                              onPressed: enabled && c.canUpload
                                  ? () {
                                      if (_form.currentState!.validate()) {
                                        unawaited(c.upload());
                                      }
                                    }
                                  : null,
                              child: const Text('Belgeyi yükle'),
                            ),
                          ],
                        ],
                        if (c.uploading) ...[
                          LinearProgressIndicator(
                            value: c.progress,
                            semanticsLabel: 'Belge aktarılıyor',
                          ),
                          Text(
                            c.progress < 1
                                ? 'Belge aktarılıyor: %${(c.progress * 100).round()}'
                                : 'Sunucu yüklemeyi doğruluyor…',
                          ),
                        ],
                        if (c.error != null)
                          Semantics(
                            liveRegion: true,
                            child: Text(
                              c.error!,
                              style: TextStyle(
                                color: Theme.of(context).colorScheme.error,
                              ),
                            ),
                          ),
                        if (c.message != null)
                          Semantics(liveRegion: true, child: Text(c.message!)),
                        if (c.uncertain)
                          OutlinedButton(
                            onPressed: () =>
                                Navigator.pop(context, 'review_history'),
                            child: const Text('Belge geçmişini kontrol et'),
                          ),
                        if (c.uploaded != null) ...[
                          TextButton(
                            onPressed: () => Navigator.pop(context, 'uploaded'),
                            child: const Text('Belge geçmişine dön'),
                          ),
                          const SizedBox(height: 16),
                          Text(switch (c.uploaded!.document?.status) {
                            'clean' =>
                              'Belge güvenlik kontrolünden geçti. Paylaşım için ayrıca onay vermelisiniz.',
                            'rejected' =>
                              'Belge güvenlik kontrolünde kabul edilmedi. Paylaşılamaz.',
                            _ =>
                              'Belgeniz alındı. Güvenlik kontrolü tamamlanmadan paylaşılamaz.',
                          }),
                          OutlinedButton(
                            onPressed: c.loading ? null : c.refreshUploaded,
                            child: const Text(
                              'Belge paylaşılabilirliğini kontrol et',
                            ),
                          ),
                          FilledButton.tonal(
                            onPressed: c.relationship != null && !c.loading
                                ? () => _share(document: true)
                                : null,
                            child: const Text('Bu belgenin paylaşımını seç'),
                          ),
                        ],
                        if (!c.ready && !c.loading && !c.uploading)
                          TextButton(
                            onPressed: c.loadRelationship,
                            child: const Text('Bağlantı durumunu yenile'),
                          ),
                      ],
                    ),
                  ),
                ),
              ),
      ),
    );
  }
}
