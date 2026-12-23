import 'package:flutter/material.dart';

import '../home/day_widgets.dart' show dayNumber;
import '../nutrition/meal_form_widgets.dart';
import '../onboarding/onboarding_theme.dart';
import 'food_analysis_api.dart';
import 'food_analysis_models.dart';
import 'food_search.dart';

/// Reads a typed decimal with a comma or a point; anything else is null.
num? typedNumber(String? text) {
  final input = text?.trim() ?? '';
  if (!RegExp(r'^\d+(?:[.,]\d+)?$').hasMatch(input)) return null;
  final value = num.parse(input.replaceAll(',', '.'));
  return value.isFinite ? value : null;
}

String? gramsError(String? text) {
  if (text == null || text.trim().isEmpty) return null;
  final value = typedNumber(text);
  return value == null || value <= 0
      ? 'Sıfırdan büyük bir gram miktarı gir (ör. 125,5).'
      : null;
}

Future<FoodSelection?> editFoodAmount(
  BuildContext context,
  FoodAnalysisApi api,
  FoodSelection selection,
  FoodItem food, {
  List<FoodItem> candidates = const [],
}) => showMealSheet<FoodSelection>(
  context,
  _FoodAmountSheet(
    api: api,
    selection: selection,
    food: food,
    candidates: candidates,
  ),
);

class _FoodAmountSheet extends StatefulWidget {
  const _FoodAmountSheet({
    required this.api,
    required this.selection,
    required this.food,
    required this.candidates,
  });
  final FoodAnalysisApi api;
  final FoodSelection selection;
  final FoodItem food;
  final List<FoodItem> candidates;
  @override
  State<_FoodAmountSheet> createState() => _FoodAmountSheetState();
}

class _FoodAmountSheetState extends State<_FoodAmountSheet> {
  late FoodPortion? _portion = widget.selection.portion;
  late final _grams = TextEditingController(
    text: widget.selection.grams?.toString().replaceAll('.', ',') ?? '',
  );
  String? _error;

  @override
  void dispose() {
    _grams.dispose();
    super.dispose();
  }

  void _apply() {
    final grams = typedNumber(_grams.text);
    final error =
        gramsError(_grams.text) ??
        (_portion == null && grams == null
            ? 'Bir porsiyon seç ya da gram yaz.'
            : null);
    if (error != null) {
      setState(() => _error = error);
      return;
    }
    Navigator.pop(
      context,
      grams != null
          ? widget.selection.choose(widget.food, grams: grams)
          : widget.selection.choose(
              widget.food,
              portion: _portion,
              portionAmount: _portion!.id == widget.selection.portion?.id
                  ? widget.selection.portionAmount
                  : 1,
            ),
    );
  }

  Future<void> _other() async {
    final other = await pickFood(
      context,
      widget.api,
      replacing: widget.selection,
      candidates: widget.candidates,
    );
    if (mounted && other != null) Navigator.pop(context, other);
  }

  @override
  Widget build(BuildContext context) => Column(
    mainAxisSize: MainAxisSize.min,
    crossAxisAlignment: CrossAxisAlignment.stretch,
    spacing: 10,
    children: [
      Text(widget.food.name, style: OnboardingTheme.heading(24)),
      Text(
        'Ne kadar yedin? (${widget.food.preparationLabel})',
        style: OnboardingTheme.hint,
      ),
      for (final portion in widget.food.portions)
        Semantics(
          selected: _portion?.id == portion.id,
          child: OutlinedButton(
            style: mealOutlineStyle().copyWith(
              backgroundColor: const WidgetStatePropertyAll(Colors.white),
              side: WidgetStatePropertyAll(
                _portion?.id == portion.id
                    ? const BorderSide(color: OnboardingTheme.ink, width: 2)
                    : const BorderSide(color: OnboardingTheme.border),
              ),
            ),
            onPressed: () => setState(() {
              _portion = portion;
              _grams.clear();
              _error = null;
            }),
            child: Row(
              children: [
                Expanded(child: Text(portion.label)),
                const SizedBox(width: 10),
                Text('${dayNumber(portion.grams)} g'),
              ],
            ),
          ),
        ),
      TextField(
        controller: _grams,
        keyboardType: const TextInputType.numberWithOptions(decimal: true),
        decoration: mealInput(
          'Tarttıysan gram yaz',
          hint: 'Örn. 180',
        ).copyWith(errorText: _error),
        onChanged: (text) => setState(() {
          if (text.trim().isNotEmpty) _portion = null;
          _error = null;
        }),
        onSubmitted: (_) => _apply(),
      ),
      FilledButton(onPressed: _apply, child: const Text('Uygula')),
      MealLink('Bu yemek değil, başka seç', onPressed: _other),
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Vazgeç'),
      ),
    ],
  );
}
