import 'dart:async';
import 'package:flutter/material.dart';
import '../../core/network/document_download.dart';
import '../../core/theme/app_tokens.dart';
import 'lab_document_picker.dart';
import 'lab_reports_api.dart';

class LabDocumentViewerPage extends StatefulWidget {
  const LabDocumentViewerPage({
    required this.api,
    required this.reportId,
    this.reader,
    super.key,
  });
  final LabReportsApi api;
  final String reportId;
  final LabDocumentPicker? reader;
  @override
  State<LabDocumentViewerPage> createState() => _LabDocumentViewerPageState();
}

class _LabDocumentViewerPageState extends State<LabDocumentViewerPage>
    with WidgetsBindingObserver {
  late final _owner = widget.api.session.user?.id;
  late final _reader = widget.reader ?? LabDocumentPicker();
  bool _expired = false, _foreground = true, _loading = false;
  int _revision = 0, _page = 1;
  String? _error;
  ApiDocumentDownload? _request;
  LabSelectedDocument? _document;
  ImageProvider? _image;
  bool get _authorized =>
      !_expired &&
      _owner != null &&
      widget.api.session.isAuthenticated &&
      widget.api.session.user?.id == _owner;
  void _clear() {
    _request?.cancel();
    _request = null;
    _document = null;
    final old = _image;
    _image = null;
    if (old != null) unawaited(old.evict());
  }

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    widget.api.session.addListener(_ownerChanged);
    unawaited(_load());
  }

  void _ownerChanged() {
    if (!_authorized && mounted) {
      setState(() {
        _expired = true;
        ++_revision;
        _clear();
        _error = null;
        _loading = false;
      });
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    ++_revision;
    _clear();
    if (mounted) setState(() => _loading = false);
    // Returning requires an explicit fresh authorized download; no stale preview.
  }

  Future<void> _load() async {
    if (!_authorized || !_foreground || _loading) return;
    final revision = ++_revision;
    bool current() =>
        mounted && _authorized && _foreground && revision == _revision;
    setState(() {
      _clear();
      _error = null;
      _loading = true;
    });
    try {
      final report = await widget.api.get(widget.reportId);
      if (!current()) return;
      final doc = report.document;
      if (doc == null || doc.status != 'clean') {
        throw const LabApiException(
          'Belge güvenlik kontrolünden geçmediği için açılamıyor.',
        );
      }
      final request = ApiDocumentDownload(report.id, doc.mediaType, doc.size);
      _request = request;
      final original = await widget.api.download(request);
      if (!current()) return;
      final validated = await _reader.validate(
        original.bytes,
        name: doc.name,
        expectPdf: doc.mediaType == 'application/pdf',
      );
      if (!current()) return;
      if (validated.mediaType != doc.mediaType ||
          doc.pageCount != null && validated.pages != doc.pageCount) {
        throw const LabApiException('Belge içeriği metadata ile uyuşmuyor.');
      }
      setState(() {
        _document = validated;
        _page = 1;
        _image = MemoryImage(validated.preview);
      });
    } catch (e) {
      if (current()) {
        setState(
          () => _error = e is LabApiException
              ? e.message
              : e is LabDocumentException
              ? e.message
              : 'Belge güvenli şekilde açılamadı.',
        );
      }
    } finally {
      if (current()) {
        setState(() {
          _loading = false;
          _request = null;
        });
      }
    }
  }

  Future<void> _render(int page) async {
    if (!_authorized || !_foreground || _loading || _document == null) return;
    final document = _document!;
    final revision = ++_revision;
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final result = await _reader.pdf.read(document.bytes, page: page);
      if (mounted && _authorized && _foreground && revision == _revision) {
        final old = _image;
        if (old != null) unawaited(old.evict());
        setState(() {
          _page = page;
          _image = MemoryImage(result.preview);
        });
      }
    } catch (_) {
      if (mounted && _authorized && _foreground && revision == _revision) {
        setState(() => _error = 'PDF sayfası açılamadı.');
      }
    } finally {
      if (mounted && _authorized && _foreground && revision == _revision) {
        setState(() => _loading = false);
      }
    }
  }

  @override
  void dispose() {
    ++_revision;
    _clear();
    widget.api.session.removeListener(_ownerChanged);
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: const Text('Orijinal belge')),
    body: !_authorized || !_foreground
        ? const Center(child: Text('Belge gizlendi.'))
        : Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(
                maxWidth: AppTokens.contentMaxWidth,
              ),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  if (_loading)
                    const LinearProgressIndicator(
                      semanticsLabel: 'Belge güvenli olarak açılıyor',
                    ),
                  if (_error != null) Text(_error!),
                  if (_document != null)
                    Text(
                      _document!.name,
                      maxLines: 3,
                      overflow: TextOverflow.ellipsis,
                    ),
                  if (_image != null)
                    SizedBox(
                      height: MediaQuery.sizeOf(context).height * .6,
                      child: InteractiveViewer(
                        child: Image(
                          image: _image!,
                          fit: BoxFit.contain,
                          semanticLabel: 'Orijinal tahlil belgesi',
                          errorBuilder: (_, e, s) =>
                              const Text('Belge gösterilemiyor.'),
                        ),
                      ),
                    ),
                  if (_document?.mediaType == 'application/pdf')
                    Row(
                      children: [
                        IconButton(
                          tooltip: 'Önceki PDF sayfası',
                          onPressed: !_loading && _page > 1
                              ? () => _render(_page - 1)
                              : null,
                          icon: const Icon(Icons.chevron_left),
                        ),
                        Expanded(
                          child: Text(
                            'Sayfa $_page / ${_document!.pages}',
                            textAlign: TextAlign.center,
                          ),
                        ),
                        IconButton(
                          tooltip: 'Sonraki PDF sayfası',
                          onPressed: !_loading && _page < _document!.pages
                              ? () => _render(_page + 1)
                              : null,
                          icon: const Icon(Icons.chevron_right),
                        ),
                      ],
                    ),
                  TextButton.icon(
                    onPressed: _loading ? null : _load,
                    icon: const Icon(Icons.refresh),
                    label: const Text('Belgeyi yeniden aç'),
                  ),
                ],
              ),
            ),
          ),
  );
}
