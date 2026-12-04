import 'dart:async';
import 'package:flutter/material.dart';
import '../dietitians/dietitian_api.dart';

/// Select an owned relationship, including ended ones for revocation. No grant
/// is made here. Old relationship IDs are never copied to the active one.
class LabRelationshipSheet extends StatefulWidget {
  const LabRelationshipSheet({required this.api, super.key});
  final DietitianApi api;
  @override
  State<LabRelationshipSheet> createState() => _LabRelationshipSheetState();
}

class _LabRelationshipSheetState extends State<LabRelationshipSheet>
    with WidgetsBindingObserver {
  late final _owner = widget.api.session.user?.id;
  bool _expired = false, _foreground = true, _loading = false;
  int _page = 1, _total = 0, _revision = 0;
  String? _activeError, _historyError;
  List<RelationshipResponse> _rows = [];
  RelationshipResponse? _active;
  bool get _authorized =>
      !_expired &&
      _owner != null &&
      widget.api.session.isAuthenticated &&
      widget.api.session.user?.id == _owner;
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
        _rows = [];
        _active = null;
      });
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    _foreground = state == AppLifecycleState.resumed;
    ++_revision;
    if (mounted) {
      setState(() {
        _rows = [];
        _active = null;
        _loading = false;
      });
    }
    if (_foreground) unawaited(_load());
  }

  Future<void> _load({int? page}) async {
    if (!_authorized || !_foreground || _loading) return;
    final revision = ++_revision, target = page ?? _page;
    bool current() =>
        mounted && _authorized && _foreground && revision == _revision;
    setState(() {
      _loading = true;
      _activeError = null;
      _historyError = null;
      _rows = [];
      _active = null;
    });
    try {
      final active = await widget.api.relationships(status: 'active');
      if (!current()) return;
      setState(() => _active = active.items.firstOrNull);
    } catch (_) {
      if (!current()) return;
      setState(() => _activeError = 'Aktif bağlantı yüklenemedi.');
    }
    try {
      final ended = await widget.api.relationships(
        status: 'ended',
        page: target,
      );
      if (!current()) return;
      setState(() {
        _rows = ended.items;
        _total = ended.totalCount;
        _page = target;
      });
    } catch (_) {
      if (current()) {
        setState(() => _historyError = 'Sona ermiş bağlantılar yüklenemedi.');
      }
    } finally {
      if (current()) setState(() => _loading = false);
    }
  }

  @override
  void dispose() {
    ++_revision;
    widget.api.session.removeListener(_ownerChanged);
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => SafeArea(
    child: SizedBox(
      height: MediaQuery.sizeOf(context).height * .7,
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          Text(
            'Paylaşım için diyetisyen bağlantısı',
            style: Theme.of(context).textTheme.titleLarge,
          ),
          if (!_authorized || !_foreground)
            const Text('Bağlantı bilgileri gizlendi.')
          else ...[
            const Text(
              'Sona ermiş bağlantılarda yeni erişim açılamaz; mevcut seçimler ve onay geri çekilebilir.',
            ),
            if (_loading) const LinearProgressIndicator(),
            if (_activeError != null) Text(_activeError!),
            if (_historyError != null) Text(_historyError!),
            TextButton(
              onPressed: _loading ? null : _load,
              child: const Text('Bağlantıları yenile'),
            ),
            if (_active != null)
              ListTile(
                title: const Text('Aktif diyetisyen bağlantısı'),
                onTap: () => Navigator.pop(context, _active),
              ),
            if (!_loading && _historyError == null) ...[
              for (var i = 0; i < _rows.length; i++)
                ListTile(
                  title: Text(
                    'Sona ermiş bağlantı ${(_page - 1) * DietitianApi.pageSize + i + 1}',
                  ),
                  subtitle: const Text(
                    'Erişim kapalı · Paylaşım seçimini veya onayı geri çek',
                  ),
                  onTap: () => Navigator.pop(context, _rows[i]),
                ),
              if (_active == null && _activeError == null && _rows.isEmpty)
                const Text('Bu sayfada diyetisyen bağlantısı yok.'),
              Wrap(
                spacing: 8,
                children: [
                  TextButton(
                    onPressed: _page > 1 ? () => _load(page: _page - 1) : null,
                    child: const Text('Önceki bağlantılar'),
                  ),
                  if (_page * DietitianApi.pageSize < _total)
                    TextButton(
                      onPressed: () => _load(page: _page + 1),
                      child: const Text('Sonraki bağlantılar'),
                    ),
                ],
              ),
            ],
          ],
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Vazgeç'),
          ),
        ],
      ),
    ),
  );
}
