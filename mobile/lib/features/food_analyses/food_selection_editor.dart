import 'package:flutter/material.dart';
import '../../core/theme/app_tokens.dart';
import 'food_analysis_api.dart';
import 'food_analysis_models.dart';

const foodPreparationLabels = {
  'raw': 'Pişmeden önce',
  'cooked': 'Pişmiş',
  'ready': 'Hazır tüketilen',
  'unknown': 'Belirtilmemiş',
};
Future<FoodSelection?> editFoodSelection(
  BuildContext context,
  FoodAnalysisApi api,
  FoodSelection initial, {
  List<FoodItem> candidates = const [],
}) => showModalBottomSheet<FoodSelection>(
  context: context,
  isScrollControlled: true,
  useSafeArea: true,
  builder: (_) =>
      FoodSelectionEditor(api: api, initial: initial, candidates: candidates),
);

class FoodSelectionEditor extends StatefulWidget {
  const FoodSelectionEditor({
    required this.api,
    required this.initial,
    this.candidates = const [],
    super.key,
  });
  final FoodAnalysisApi api;
  final FoodSelection initial;
  final List<FoodItem> candidates;
  @override
  State<FoodSelectionEditor> createState() => _FoodSelectionEditorState();
}

class _FoodSelectionEditorState extends State<FoodSelectionEditor> {
  final _form = GlobalKey<FormState>();
  late final _name = TextEditingController(text: widget.initial.name);
  late final _quantity = TextEditingController(
    text:
        (widget.initial.portionAmount ?? widget.initial.grams)?.toString() ??
        '',
  );
  late FoodItem? _food = widget.initial.food;
  late FoodPortion? _portion = widget.initial.portion;
  late String _mode = widget.initial.portion != null
      ? 'portion'
      : widget.initial.grams != null
      ? 'grams'
      : 'unknown';
  bool _searching = false;
  @override
  void dispose() {
    _name.dispose();
    _quantity.dispose();
    super.dispose();
  }

  Future<void> _choose() async {
    setState(() => _searching = true);
    final food = await showModalBottomSheet<FoodItem>(
      context: context,
      isScrollControlled: true,
      useSafeArea: true,
      builder: (_) => FoodCatalogPicker(
        api: widget.api,
        candidates: widget.candidates,
        query: _name.text,
      ),
    );
    if (!mounted) return;
    setState(() {
      _searching = false;
      if (food != null) {
        _food = food;
        _name.text = food.name;
        _portion = null;
        _mode = 'unknown';
        _quantity.clear();
      }
    });
  }

  void _done() {
    if (!_form.currentState!.validate()) return;
    final amount = num.tryParse(_quantity.text.trim().replaceAll(',', '.'));
    final selection = FoodSelection(
      name: _name.text.trim(),
      suggestionIndex: widget.initial.suggestionIndex,
      food: _food,
      grams: _mode == 'grams' ? amount : null,
      portion: _mode == 'portion' ? _portion : null,
      portionAmount: _mode == 'portion' ? amount : null,
    );
    if (selection.valid) Navigator.pop(context, selection);
  }

  @override
  Widget build(BuildContext context) => Padding(
    padding: EdgeInsets.fromLTRB(
      16,
      16,
      16,
      16 + MediaQuery.viewInsetsOf(context).bottom,
    ),
    child: ConstrainedBox(
      constraints: BoxConstraints(
        maxHeight: MediaQuery.sizeOf(context).height * .82,
      ),
      child: Form(
        key: _form,
        child: SingleChildScrollView(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(
                'Besin ve miktar',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              const SizedBox(height: 16),
              TextFormField(
                controller: _name,
                decoration: const InputDecoration(labelText: 'Yemek adı'),
                maxLength: 2000,
                validator: (v) =>
                    v == null || v.trim().isEmpty ? 'Yemek adı girin.' : null,
              ),
              if (_food != null) ...[
                Text(
                  'Katalog: ${_food!.name} · ${foodPreparationLabels[_food!.preparation]}',
                ),
                Text(
                  '${_food!.sourceLabel} · sürüm ${_food!.version}',
                  style: Theme.of(context).textTheme.bodySmall,
                ),
              ] else
                const Text(
                  'Katalog seçilmedi. Besin değerleri bilinmiyor olarak kalır.',
                ),
              OutlinedButton.icon(
                onPressed: _searching ? null : _choose,
                icon: const Icon(Icons.search),
                label: const Text('Katalogdan seç / değiştir'),
              ),
              if (_food != null)
                TextButton(
                  onPressed: () => setState(() {
                    _food = null;
                    _portion = null;
                    _mode = 'unknown';
                    _quantity.clear();
                  }),
                  child: const Text('Katalog eşleşmesini kaldır'),
                ),
              const SizedBox(height: 12),
              DropdownButtonFormField<String>(
                initialValue: _mode,
                key: ValueKey('mode_$_mode'),
                isExpanded: true,
                decoration: const InputDecoration(labelText: 'Miktar yöntemi'),
                items: [
                  const DropdownMenuItem(
                    value: 'unknown',
                    child: Text('Miktar bilinmiyor'),
                  ),
                  const DropdownMenuItem(
                    value: 'grams',
                    child: Text('Doğruladığım gramaj'),
                  ),
                  if (_food?.portions.isNotEmpty == true)
                    const DropdownMenuItem(
                      value: 'portion',
                      child: Text('Kaynaklı katalog porsiyonu'),
                    ),
                ],
                onChanged: (v) => setState(() {
                  _mode = v!;
                  _quantity.clear();
                  _portion = null;
                }),
              ),
              if (_mode == 'portion') ...[
                const SizedBox(height: 12),
                DropdownButtonFormField<FoodPortion>(
                  initialValue: _portion,
                  isExpanded: true,
                  decoration: const InputDecoration(
                    labelText: 'Katalog porsiyonu',
                  ),
                  items: _food!.portions
                      .map(
                        (p) => DropdownMenuItem(
                          value: p,
                          child: Text(
                            '${p.label} · ${p.grams} g / ${p.amount}',
                            overflow: TextOverflow.ellipsis,
                          ),
                        ),
                      )
                      .toList(),
                  onChanged: (p) => setState(() => _portion = p),
                  validator: (p) => p == null ? 'Bir porsiyon seçin.' : null,
                ),
              ],
              if (_mode != 'unknown') ...[
                const SizedBox(height: 12),
                TextFormField(
                  controller: _quantity,
                  keyboardType: const TextInputType.numberWithOptions(
                    decimal: true,
                  ),
                  decoration: InputDecoration(
                    labelText: _mode == 'grams'
                        ? 'Doğruladığım miktar (g)'
                        : 'Porsiyon miktarı',
                  ),
                  validator: (v) {
                    final n = num.tryParse(
                      (v ?? '').trim().replaceAll(',', '.'),
                    );
                    return n == null || !n.isFinite || n <= 0
                        ? 'Sıfırdan büyük geçerli bir miktar girin.'
                        : null;
                  },
                ),
              ],
              const Padding(
                padding: EdgeInsets.symmetric(vertical: 16),
                child: Text(
                  'Fotoğraf gramajı doğrulamaz. Yalnız bildiğiniz miktarı girin; bilmiyorsanız boş bırakın.',
                ),
              ),
              FilledButton(
                onPressed: _searching ? null : _done,
                child: const Text('Seçimi uygula'),
              ),
            ],
          ),
        ),
      ),
    ),
  );
}

class FoodCatalogPicker extends StatefulWidget {
  const FoodCatalogPicker({
    required this.api,
    required this.query,
    this.candidates = const [],
    super.key,
  });
  final FoodAnalysisApi api;
  final String query;
  final List<FoodItem> candidates;
  @override
  State<FoodCatalogPicker> createState() => _FoodCatalogPickerState();
}

class _FoodCatalogPickerState extends State<FoodCatalogPicker> {
  late final _query = TextEditingController(
    text: widget.query.length <= 200 ? widget.query : '',
  );
  late List<FoodItem> _rows = widget.candidates;
  final _form = GlobalKey<FormState>();
  String? _preparation, _error;
  bool _busy = false, _searched = false;
  int _page = 1, _total = 0, _revision = 0;
  @override
  void dispose() {
    ++_revision;
    _query.dispose();
    super.dispose();
  }

  void _invalidate() {
    setState(() {
      ++_revision;
      _rows = [];
      _page = 1;
      _total = 0;
      _error = null;
      _searched = false;
      _busy = false;
    });
  }

  Future<void> _search(int page) async {
    if (_busy || !_form.currentState!.validate()) return;
    final revision = ++_revision;
    final owner = widget.api.session.user?.id;
    setState(() {
      _busy = true;
      _error = null;
      _rows = [];
    });
    try {
      final result = await widget.api.search(
        _query.text,
        preparation: _preparation,
        page: page,
      );
      if (mounted &&
          revision == _revision &&
          widget.api.session.user?.id == owner) {
        setState(() {
          _rows = result.items;
          _page = page;
          _total = result.total;
          _searched = true;
        });
      }
    } catch (e) {
      if (mounted && revision == _revision) {
        setState(
          () =>
              _error = e is FoodApiException ? e.message : 'Katalog okunamadı.',
        );
      }
    } finally {
      if (mounted && revision == _revision) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => SizedBox(
    height: MediaQuery.sizeOf(context).height * .86,
    child: Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: AppTokens.contentMaxWidth),
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(
                'Besin kataloğu',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              const Text(
                'Adaylar otomatik seçilmez. Adı, çiğ/pişmiş bilgisini ve kaynağı kontrol edin.',
              ),
              Form(
                key: _form,
                child: TextFormField(
                  controller: _query,
                  maxLength: 200,
                  onChanged: (_) => _invalidate(),
                  decoration: const InputDecoration(
                    labelText: 'Türkçe besin ara',
                  ),
                  textInputAction: TextInputAction.search,
                  onFieldSubmitted: (_) => _search(1),
                  validator: (v) => v == null || v.trim().isEmpty
                      ? 'Aramak için bir besin adı girin.'
                      : null,
                ),
              ),
              DropdownButtonFormField<String>(
                initialValue: _preparation,
                isExpanded: true,
                decoration: const InputDecoration(
                  labelText: 'Hazırlama filtresi',
                ),
                items: [
                  const DropdownMenuItem(value: null, child: Text('Tümü')),
                  for (final e in foodPreparationLabels.entries)
                    DropdownMenuItem(value: e.key, child: Text(e.value)),
                ],
                onChanged: (v) {
                  _preparation = v;
                  _invalidate();
                },
              ),
              OutlinedButton.icon(
                onPressed: _busy ? null : () => _search(1),
                icon: const Icon(Icons.search),
                label: const Text('Ara'),
              ),
              if (_busy) const LinearProgressIndicator(),
              if (_error != null)
                Text(
                  _error!,
                  style: TextStyle(color: Theme.of(context).colorScheme.error),
                ),
              if (_searched)
                Text('$_total sonuç · Sayfa $_page')
              else if (_rows.isNotEmpty)
                const Text('Analizin katalog adayları'),
              if (!_busy && _rows.isEmpty)
                const Text(
                  'Eşleşme yok. Başka bir adla arayabilir veya katalog seçmeden devam edebilirsiniz.',
                ),
              Expanded(
                child: ListView(
                  children: [
                    for (final food in _rows)
                      ListTile(
                        title: Text(food.name),
                        subtitle: Text(
                          '${foodPreparationLabels[food.preparation]} · ${food.sourceLabel}\n100 g: ${foodValue(food.nutrients[0], unit: 'kcal')}',
                        ),
                        trailing: const Icon(Icons.chevron_right),
                        onTap: _busy
                            ? null
                            : () => Navigator.pop(context, food),
                      ),
                  ],
                ),
              ),
              if (_searched)
                Row(
                  mainAxisAlignment: MainAxisAlignment.spaceBetween,
                  children: [
                    TextButton(
                      onPressed: !_busy && _page > 1
                          ? () => _search(_page - 1)
                          : null,
                      child: const Text('Önceki'),
                    ),
                    TextButton(
                      onPressed: !_busy && _page * 20 < _total
                          ? () => _search(_page + 1)
                          : null,
                      child: const Text('Sonraki'),
                    ),
                  ],
                ),
            ],
          ),
        ),
      ),
    ),
  );
}
