import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../appearance/limely_palette.dart';
import '../nutrition/meal_form_widgets.dart';
import '../onboarding/onboarding_theme.dart';
import 'food_analysis_api.dart';
import 'food_analysis_models.dart';

/// Searches the food list while typing.
class FoodSearch extends StatefulWidget {
  const FoodSearch({
    required this.api,
    required this.onPicked,
    this.enabled = true,
    this.query = '',
    this.candidates = const [],
    this.onName,
    super.key,
  });
  final FoodAnalysisApi api;
  final ValueChanged<FoodItem> onPicked;
  final bool enabled;
  final String query;

  /// Shown until something is typed.
  final List<FoodItem> candidates;

  /// Offers the typed name itself when the food is not listed.
  final ValueChanged<String>? onName;
  @override
  State<FoodSearch> createState() => _FoodSearchState();
}

class _FoodSearchState extends State<FoodSearch> {
  late final _query = TextEditingController(text: widget.query);
  late List<FoodItem> _rows = widget.candidates;
  Timer? _delay;
  String? _error;

  /// What the shown rows were found with; shorter than the typed text when
  /// only similar foods are listed.
  String _found = '';
  bool _busy = false, _searched = false;
  int _revision = 0, _page = 1, _total = 0;

  @override
  void initState() {
    super.initState();
    if (_rows.isEmpty && widget.query.trim().isNotEmpty) _changed(widget.query);
  }

  @override
  void dispose() {
    ++_revision;
    _delay?.cancel();
    _query.dispose();
    super.dispose();
  }

  void _changed(String text) {
    _delay?.cancel();
    final ready = text.trim().length >= 2;
    setState(() {
      ++_revision;
      _rows = ready ? [] : widget.candidates;
      _error = null;
      _searched = false;
      _total = 0;
      _busy = ready;
    });
    if (ready) {
      _delay = Timer(const Duration(milliseconds: 350), () => _search(1));
    }
  }

  Future<void> _search(int page) async {
    final revision = ++_revision;
    final session = widget.api.session, owner = session.user?.id;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      var query = page == 1 ? _query.text.trim() : _found;
      var result = await widget.api.search(query, page: page);
      bool stale() =>
          !mounted || revision != _revision || session.user?.id != owner;
      if (stale()) return;
      // "Izgara tavuk göğsü" is not listed but "tavuk göğsü" is: a Turkish dish
      // is named by its last words, so the leading ones are dropped.
      for (
        var tries = 0;
        page == 1 && result.total == 0 && tries < 3;
        tries++
      ) {
        final space = query.indexOf(RegExp(r'\s'));
        if (space < 0) break;
        final shorter = query.substring(space).trim();
        if (shorter.length < 3) break;
        query = shorter;
        result = await widget.api.search(query);
        if (stale()) return;
      }
      setState(() {
        _found = query;
        _rows = page == 1 ? result.items : [..._rows, ...result.items];
        _page = page;
        _total = result.total;
        _searched = true;
      });
    } catch (e) {
      if (mounted && revision == _revision) {
        setState(
          () => _error = e is FoodApiException
              ? e.message
              : 'Yemek listesi okunamadı. Biraz sonra yeniden dene.',
        );
      }
    } finally {
      if (mounted && revision == _revision) setState(() => _busy = false);
    }
  }

  void _pick(FoodItem food) {
    FocusScope.of(context).unfocus();
    _query.clear();
    _changed('');
    widget.onPicked(food);
  }

  @override
  Widget build(BuildContext context) {
    final palette = LimelyPalette.of(context);
    final name = _query.text.trim();
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      spacing: 10,
      children: [
        TextField(
          controller: _query,
          enabled: widget.enabled,
          textInputAction: TextInputAction.search,
          inputFormatters: [LengthLimitingTextInputFormatter(200)],
          decoration: mealInput('Yemek ara', hint: 'Çorba, pilav, yumurta…'),
          onChanged: _changed,
        ),
        if (_busy && _rows.isEmpty)
          LinearProgressIndicator(
            color: OnboardingTheme.ink,
            backgroundColor: palette.border,
            semanticsLabel: 'Yemek aranıyor',
          ),
        if (_error != null) ...[
          MealNotice(_error!, error: true),
          MealLink('Yeniden dene', onPressed: () => _search(1)),
        ],
        if (_searched && _rows.isEmpty)
          const MealNotice(
            'Listemizde bulamadık. Başka bir adla arayabilirsin.',
          ),
        if (_searched && _rows.isNotEmpty && _found != name)
          MealNotice('“$name” listemizde yok. Buna benzeyenler:'),
        if (_rows.isNotEmpty)
          Material(
            color: Colors.white,
            clipBehavior: Clip.antiAlias,
            shape: RoundedRectangleBorder(
              borderRadius: BorderRadius.circular(20),
              side: BorderSide(color: palette.border),
            ),
            child: Column(
              children: [
                for (final (index, food) in _rows.indexed) ...[
                  if (index > 0) Divider(height: 1, color: palette.border),
                  _row(food),
                ],
                if (_searched && _rows.length < _total)
                  MealLink(
                    'Daha fazla göster',
                    onPressed: _busy ? null : () => _search(_page + 1),
                  ),
              ],
            ),
          ),
        if (widget.onName != null && name.isNotEmpty && !_busy)
          OutlinedButton(
            style: mealOutlineStyle(),
            onPressed: () => widget.onName!(name),
            child: Text('“$name” adıyla, kalorisiz ekle'),
          ),
      ],
    );
  }

  Widget _row(FoodItem food) {
    final portion = food.usualPortion;
    final kcal = food.nutrients[0];
    final grams = portion == null ? 100 : portion.grams / portion.amount;
    return ListTile(
      enabled: widget.enabled,
      title: Text(food.name, style: mealTitleStyle),
      subtitle: Text(
        '${portion?.label ?? '100 g'} · ${food.preparationLabel}',
        style: OnboardingTheme.hint,
      ),
      trailing: Text(
        kcal == null ? 'Kalori yok' : '${(kcal * grams / 100).round()} kcal',
        style: const TextStyle(
          fontSize: 14,
          fontWeight: FontWeight.w600,
          color: OnboardingTheme.ink,
        ),
      ),
      onTap: () => _pick(food),
    );
  }
}

/// Lets the person pick a food; the listed household portion comes with it.
Future<FoodSelection?> pickFood(
  BuildContext context,
  FoodAnalysisApi api, {
  FoodSelection? replacing,
  List<FoodItem> candidates = const [],
  bool allowName = false,
}) => showMealSheet<FoodSelection>(
  context,
  Builder(
    builder: (context) {
      final base = replacing ?? FoodSelection(name: '');
      return Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text('Yemeği seç', style: OnboardingTheme.heading(24)),
          const SizedBox(height: 16),
          FoodSearch(
            api: api,
            query: base.name.length <= 200 ? base.name : '',
            candidates: candidates,
            onPicked: (food) => Navigator.pop(
              context,
              base.choose(food, portion: food.usualPortion),
            ),
            onName: allowName
                ? (name) => Navigator.pop(
                    context,
                    FoodSelection(
                      key: base.key,
                      name: name,
                      suggestionIndex: base.suggestionIndex,
                    ),
                  )
                : null,
          ),
          const SizedBox(height: 8),
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Vazgeç'),
          ),
        ],
      );
    },
  ),
);
