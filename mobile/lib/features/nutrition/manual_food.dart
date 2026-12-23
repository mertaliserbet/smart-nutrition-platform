import 'package:flutter/material.dart';

import '../food_analyses/food_amount_sheet.dart';
import '../food_analyses/food_analysis_models.dart';
import '../onboarding/onboarding_theme.dart';
import 'meal_form_widgets.dart';
import 'meal_log_api.dart';

/// A food in "Kendin yaz": either picked from the food list or typed in.
class ManualFood {
  ManualFood.listed(FoodSelection this.selection)
    : name = selection.name,
      grams = null,
      values = const [],
      isEstimated = true,
      original = null;

  const ManualFood.typed({
    required this.name,
    required this.values,
    this.grams,
    this.isEstimated = true,
  }) : selection = null,
       original = null;

  ManualFood.saved(MealLogItem this.original)
    : selection = null,
      name = original.displayName,
      grams = original.quantityGrams,
      values = [
        original.caloriesKcal,
        original.proteinGrams,
        original.carbsGrams,
        original.fatGrams,
      ],
      isEstimated = original.isEstimated;

  final FoodSelection? selection;
  final MealLogItem? original;
  final String name;
  final num? grams;
  final List<num?> values;
  final bool isEstimated;

  List<num?> get nutrients => selection?.nutrients ?? values;

  Map<String, Object?> input() {
    // Two decimals keep floating point leftovers out of the saved meal.
    num? tidy(num? value) => value == null || selection == null
        ? value
        : num.parse(value.toStringAsFixed(2));
    final n = nutrients;
    return {
      'displayName': name,
      'quantityGrams': tidy(selection?.totalGrams ?? grams),
      'caloriesKcal': tidy(n[0]),
      'proteinGrams': tidy(n[1]),
      'carbsGrams': tidy(n[2]),
      'fatGrams': tidy(n[3]),
      'isEstimated': isEstimated,
    };
  }
}

Future<ManualFood?> editTypedFood(BuildContext context, [ManualFood? food]) =>
    showMealSheet<ManualFood>(context, _TypedFoodSheet(food));

class _TypedFoodSheet extends StatefulWidget {
  const _TypedFoodSheet(this.food);
  final ManualFood? food;
  @override
  State<_TypedFoodSheet> createState() => _TypedFoodSheetState();
}

class _TypedFoodSheetState extends State<_TypedFoodSheet> {
  final _form = GlobalKey<FormState>();
  late final _name = TextEditingController(text: widget.food?.name);
  late final _numbers = [
    for (final value in [
      widget.food?.grams,
      ...(widget.food?.values ?? const [null, null, null, null]),
    ])
      TextEditingController(text: value?.toString().replaceAll('.', ',')),
  ];
  late bool _estimated = widget.food?.isEstimated ?? true;
  late final List<String> _untouched;

  @override
  void initState() {
    super.initState();
    // Read before anything is typed.
    _untouched = [for (final n in _numbers) n.text];
  }

  /// Values belong to the saved amount, so they follow it until typed over.
  void _scale(String text) {
    final old = widget.food?.grams, grams = typedNumber(text);
    if (old == null || old <= 0 || grams == null || grams <= 0) return;
    for (var i = 1; i < _numbers.length; i++) {
      final value = widget.food!.values[i - 1];
      if (value == null || _numbers[i].text != _untouched[i]) continue;
      final scaled = num.parse((value * grams / old).toStringAsFixed(2));
      _untouched[i] = _numbers[i].text = scaled.toString().replaceAll('.', ',');
    }
  }

  @override
  void dispose() {
    _name.dispose();
    for (final number in _numbers) {
      number.dispose();
    }
    super.dispose();
  }

  void _apply() {
    if (!_form.currentState!.validate()) return;
    final values = [for (final n in _numbers) typedNumber(n.text)];
    Navigator.pop(
      context,
      ManualFood.typed(
        name: _name.text.trim(),
        grams: values.first,
        values: values.sublist(1),
        isEstimated: _estimated,
      ),
    );
  }

  Widget _number(int index, String label) => TextFormField(
    controller: _numbers[index],
    keyboardType: const TextInputType.numberWithOptions(decimal: true),
    decoration: mealInput(label),
    onChanged: index == 0 ? _scale : null,
    validator: index == 0
        ? gramsError
        : (text) =>
              text == null || text.trim().isEmpty || typedNumber(text) != null
              ? null
              : 'Sıfır veya daha büyük bir sayı gir.',
  );

  @override
  Widget build(BuildContext context) => Form(
    key: _form,
    child: Column(
      mainAxisSize: MainAxisSize.min,
      crossAxisAlignment: CrossAxisAlignment.stretch,
      spacing: 12,
      children: [
        Text('Değerini kendin gir', style: OnboardingTheme.heading(24)),
        const Text(
          'Bilmediklerini boş bırakabilirsin.',
          style: OnboardingTheme.hint,
        ),
        TextFormField(
          controller: _name,
          textCapitalization: TextCapitalization.sentences,
          decoration: mealInput('Yemek adı', hint: 'Örn. Ev yapımı börek'),
          validator: (text) => text == null || text.trim().isEmpty
              ? 'Yemek adını gir.'
              : mealTextError(text),
        ),
        _number(0, 'Miktar (gram)'),
        _number(1, 'Kalori (kcal)'),
        _number(2, 'Protein (g)'),
        _number(3, 'Karbonhidrat (g)'),
        _number(4, 'Yağ (g)'),
        CheckboxListTile(
          contentPadding: EdgeInsets.zero,
          title: const Text('Bu değerler tahmini'),
          value: _estimated,
          onChanged: (value) => setState(() => _estimated = value!),
        ),
        FilledButton(
          onPressed: _apply,
          child: Text(widget.food == null ? 'Listeye ekle' : 'Uygula'),
        ),
        TextButton(
          onPressed: () => Navigator.pop(context),
          child: const Text('Vazgeç'),
        ),
      ],
    ),
  );
}

String? mealTextError(String text) =>
    text.runes.length > 2000 || text.contains('\u0000')
    ? 'En fazla 2000 karakter gir; geçersiz karakterleri kaldır.'
    : null;
