import 'package:flutter/material.dart';

import '../auth/auth_session.dart';
import '../food_analyses/food_amount_sheet.dart';
import '../food_analyses/food_analysis_api.dart';
import '../food_analyses/food_analysis_models.dart';
import '../food_analyses/food_search.dart';
import '../onboarding/onboarding_theme.dart';
import 'manual_food.dart';
import 'meal_form_widgets.dart';
import 'meal_log_api.dart';

class ManualMealLogPage extends StatefulWidget {
  const ManualMealLogPage({this.api, this.foodApi, this.initial, super.key});
  final MealLogApi? api;
  final FoodAnalysisApi? foodApi;
  final MealLog? initial;
  @override
  State<ManualMealLogPage> createState() => _ManualMealLogPageState();
}

class _ManualMealLogPageState extends State<ManualMealLogPage>
    with WidgetsBindingObserver {
  late final _note = TextEditingController(text: widget.initial?.note);
  late final _items = [
    for (final item in widget.initial?.items ?? const <MealLogItem>[])
      ManualFood.saved(item),
  ];
  late DateTime _consumedAt =
      widget.initial?.consumedAt.toLocal() ?? DateTime.now();
  late String _mealType = widget.initial?.mealType ?? mealTypeAt(_consumedAt);
  AuthSession? _session;
  MealLogApi? _api;
  FoodAnalysisApi? _foodApi;
  String? _owner, _error;
  bool _busy = false,
      _uncertain = false,
      _completed = false,
      _ownerChanged = false,
      _foreground = true;
  bool get _authorized =>
      !_ownerChanged &&
      _foreground &&
      _session?.isAuthenticated == true &&
      _session?.user?.id == _owner;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final session = AuthSessionScope.maybeOf(context) ?? widget.api?.session;
    if (_owner != null &&
        (session?.user?.id != _owner || !identical(session, _session))) {
      _ownerChanged = true;
      _note.clear();
      _items.clear();
    }
    _session = session;
    _owner ??= session?.user?.id;
    _api = widget.api ?? (session == null ? null : MealLogApi(session));
    _foodApi ??=
        widget.foodApi ?? (session == null ? null : FoodAnalysisApi(session));
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) =>
      setState(() => _foreground = state == AppLifecycleState.resumed);
  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _note.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    if (!_editable || _items.isEmpty) return;
    FocusScope.of(context).unfocus();
    if (!_authorized || _api == null) {
      setState(
        () => _error = 'Öğününü kaydetmek için yeniden giriş yapmalısın.',
      );
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    final owner = _owner;
    try {
      final body = <String, Object?>{
        'mealType': _mealType,
        'consumedAt': _consumedAt.toUtc().toIso8601String(),
        'note': _note.text.trim().isEmpty ? null : _note.text,
        'items': _items.map((item) => item.input()).toList(),
      };
      if (widget.initial == null) {
        body['source'] = 'manual';
        await _api!.create(body);
      } else {
        if (_items.length == widget.initial!.items.length &&
            _items.indexed.every(
              (entry) =>
                  identical(entry.$2.original, widget.initial!.items[entry.$1]),
            )) {
          body.remove('items');
        }
        await _api!.update(widget.initial!.id, body);
      }
      if (mounted && !_ownerChanged && _owner == owner) {
        if (_authorized) {
          Navigator.of(context).pop(true);
        } else {
          setState(() => _completed = true);
        }
      }
    } catch (error) {
      if (mounted && _owner == owner && !_ownerChanged) {
        setState(() {
          _error = error is MealLogApiException
              ? error.message
              : 'Öğün işlemi doğrulanamadı.';
          _uncertain = error is! MealLogApiException || error.uncertain;
        });
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  bool get _editable => !_busy && !_uncertain && !_completed && !_ownerChanged;

  void _replace(ManualFood old, ManualFood? value) {
    final index = _items.indexOf(old);
    if (!mounted || !_editable || value == null || index < 0) return;
    setState(() => _items[index] = value);
  }

  Future<void> _type([ManualFood? food]) async {
    final value = await editTypedFood(context, food);
    if (!mounted || !_editable || value == null) return;
    if (food != null) {
      _replace(food, value);
    } else if (_items.length < 100) {
      setState(() => _items.add(value));
    }
  }

  @override
  Widget build(BuildContext context) {
    final hidden = !_foreground || _ownerChanged;
    return MealFormPage(
      title: widget.initial == null ? 'Kendin yaz' : 'Öğünü düzenle',
      canPop: !_busy,
      footer: hidden
          ? null
          : MealFooter(
              items: [for (final item in _items) item.nutrients],
              busy: _busy,
              error: _uncertain
                  ? '${_error ?? ''} Öğünün kaydedildi mi, emin olamadık. Yeniden kaydetmeden önce geri dönüp öğün geçmişine bak.'
                        .trim()
                  : _error,
              onSave: _editable && _items.isNotEmpty ? _save : null,
            ),
      children: hidden
          ? const [
              Text(
                'Öğün bilgileri gizlendi. Oturumunu kontrol et.',
                style: OnboardingTheme.body,
              ),
            ]
          : [
              if (_completed) ...[
                const MealNotice('Öğünün kaydedildi.'),
                OutlinedButton(
                  style: mealOutlineStyle(),
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Geri dön'),
                ),
              ],
              const MealHeading('Ne yedin?'),
              if (_foodApi != null)
                FoodSearch(
                  api: _foodApi!,
                  enabled: _editable && _items.length < 100,
                  onPicked: (food) => setState(
                    () => _items.add(
                      ManualFood.listed(
                        FoodSelection(
                          name: food.name,
                        ).choose(food, portion: food.usualPortion),
                      ),
                    ),
                  ),
                ),
              for (final item in _items) _card(item),
              OutlinedButton.icon(
                style: mealOutlineStyle(),
                onPressed: _editable && _items.length < 100 ? _type : null,
                icon: const OnboardingIcon('pencil', size: 20),
                label: const Text('Listede yok, değerini ben gireyim'),
              ),
              MealDetails(
                type: _mealType,
                time: _consumedAt,
                note: _note,
                enabled: _editable,
                onType: (type) => setState(() => _mealType = type),
                onTime: (time) => setState(() => _consumedAt = time),
              ),
            ],
    );
  }

  Widget _card(ManualFood item) {
    final selection = item.selection;
    final remove = _editable ? () => setState(() => _items.remove(item)) : null;
    if (selection != null) {
      return MealSelectionCard(
        key: ValueKey(selection.key),
        selection: selection,
        onChanged: _editable
            ? (value) => _replace(item, ManualFood.listed(value))
            : null,
        onAmount: _editable
            ? (food) async {
                final value = await editFoodAmount(
                  context,
                  _foodApi!,
                  selection,
                  food,
                );
                if (value != null) _replace(item, ManualFood.listed(value));
              }
            : null,
        onSearch: _editable
            ? () async {
                final value = await pickFood(
                  context,
                  _foodApi!,
                  replacing: selection,
                );
                if (value != null) _replace(item, ManualFood.listed(value));
              }
            : null,
        onRemove: remove,
      );
    }
    return MealFoodCard(
      key: ObjectKey(item),
      name: item.name,
      subtitle: item.grams == null ? 'Miktar girilmedi' : mealGrams(item.grams),
      nutrients: item.nutrients,
      controls: Wrap(
        alignment: WrapAlignment.spaceBetween,
        children: [
          MealLink('Düzenle', onPressed: _editable ? () => _type(item) : null),
          MealLink('Çıkar', onPressed: remove),
        ],
      ),
    );
  }
}
