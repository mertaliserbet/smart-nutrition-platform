import 'package:flutter/material.dart';

import '../appearance/limely_palette.dart';
import '../food_analyses/food_analysis_models.dart';
import '../home/day_widgets.dart' show DaySurface, dayNumber;
import '../onboarding/onboarding_theme.dart';
import 'meal_log_api.dart';

/// Parts shared by "Fotoğrafla ekle" and "Kendin yaz".
const mealTitleStyle = TextStyle(
  fontSize: 17,
  height: 1.25,
  fontWeight: FontWeight.w700,
  color: OnboardingTheme.ink,
);

Future<T?> showMealSheet<T>(BuildContext context, Widget child) =>
    showModalBottomSheet<T>(
      context: context,
      useSafeArea: true,
      isScrollControlled: true,
      backgroundColor: OnboardingTheme.background,
      builder: (context) => Theme(
        data: OnboardingTheme.data,
        child: Material(
          type: MaterialType.transparency,
          child: Padding(
            padding: EdgeInsets.only(
              bottom: MediaQuery.viewInsetsOf(context).bottom,
            ),
            child: SafeArea(
              top: false,
              child: SingleChildScrollView(
                padding: const EdgeInsets.fromLTRB(20, 26, 20, 16),
                child: child,
              ),
            ),
          ),
        ),
      ),
    );

String _whole(num value) => dayNumber(value.round());
String mealGrams(num? value) =>
    value == null ? '—' : '${dayNumber(num.parse(value.toStringAsFixed(1)))} g';

/// "1 porsiyon" becomes "1,5 porsiyon"; labels without a count keep theirs.
String portionText(FoodPortion portion, num amount) =>
    portion.label.startsWith('1 ')
    ? '${dayNumber(amount)} ${portion.label.substring(2)}'
    : amount == 1
    ? portion.label
    : '${dayNumber(amount)} × ${portion.label}';

ButtonStyle mealOutlineStyle() => OutlinedButton.styleFrom(
  foregroundColor: OnboardingTheme.ink,
  minimumSize: const Size(double.infinity, 52),
  padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
  side: const BorderSide(color: OnboardingTheme.ink, width: 1.3),
  shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(17)),
  textStyle: const TextStyle(
    fontFamily: 'Figtree',
    fontSize: 16,
    fontWeight: FontWeight.w700,
  ),
);

InputDecoration mealInput(String label, {String? hint}) {
  OutlineInputBorder border(Color color, double width) => OutlineInputBorder(
    borderRadius: BorderRadius.circular(17),
    borderSide: BorderSide(color: color, width: width),
  );
  return InputDecoration(
    labelText: label,
    hintText: hint,
    filled: true,
    fillColor: Colors.white,
    errorMaxLines: 3,
    counterText: '',
    hintStyle: const TextStyle(color: OnboardingTheme.muted),
    enabledBorder: border(const Color(0xFFB9C7AC), 1.3),
    disabledBorder: border(OnboardingTheme.border, 1.3),
    focusedBorder: border(OnboardingTheme.ink, 2),
    errorBorder: border(OnboardingTheme.error, 1.3),
    focusedErrorBorder: border(OnboardingTheme.error, 2),
  );
}

class MealFormPage extends StatelessWidget {
  const MealFormPage({
    required this.title,
    required this.children,
    this.footer,
    this.canPop = true,
    super.key,
  });
  final String title;
  final List<Widget> children;
  final Widget? footer;
  final bool canPop;

  @override
  Widget build(BuildContext context) {
    // A fixed footer would cover a short screen or very large text.
    final fixed =
        MediaQuery.sizeOf(context).height > 560 &&
        MediaQuery.textScalerOf(context).scale(1) <= 1.3;
    return PopScope(
      canPop: canPop,
      child: Theme(
        data: OnboardingTheme.data,
        child: Scaffold(
          appBar: AppBar(
            backgroundColor: OnboardingTheme.background,
            surfaceTintColor: Colors.transparent,
            titleSpacing: 0,
            title: Text(
              title,
              style: const TextStyle(
                fontSize: 18,
                fontWeight: FontWeight.w700,
                color: OnboardingTheme.ink,
              ),
            ),
          ),
          bottomNavigationBar: footer == null || !fixed
              ? null
              : DecoratedBox(
                  decoration: BoxDecoration(
                    color: OnboardingTheme.background,
                    border: Border(
                      top: BorderSide(color: LimelyPalette.of(context).border),
                    ),
                  ),
                  child: SafeArea(
                    top: false,
                    child: Padding(
                      padding: const EdgeInsets.fromLTRB(18, 12, 18, 12),
                      child: Center(
                        heightFactor: 1,
                        child: ConstrainedBox(
                          constraints: const BoxConstraints(maxWidth: 600),
                          child: footer,
                        ),
                      ),
                    ),
                  ),
                ),
          body: SafeArea(
            child: SingleChildScrollView(
              keyboardDismissBehavior: ScrollViewKeyboardDismissBehavior.onDrag,
              padding: const EdgeInsets.fromLTRB(18, 4, 18, 22),
              child: Center(
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 600),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    spacing: 14,
                    children: [
                      ...children,
                      if (footer != null && !fixed) footer!,
                    ],
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class MealHeading extends StatelessWidget {
  const MealHeading(this.title, {this.text, this.centered = false, super.key});
  final String title;
  final String? text;
  final bool centered;

  @override
  Widget build(BuildContext context) {
    final align = centered ? TextAlign.center : TextAlign.start;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Semantics(
          header: true,
          child: Text(
            title,
            textAlign: align,
            style: OnboardingTheme.heading(centered ? 25 : 23),
          ),
        ),
        if (text != null) ...[
          const SizedBox(height: 6),
          Text(text!, textAlign: align, style: OnboardingTheme.hint),
        ],
      ],
    );
  }
}

class MealNotice extends StatelessWidget {
  const MealNotice(this.text, {this.error = false, super.key});
  final String text;
  final bool error;

  @override
  Widget build(BuildContext context) => Semantics(
    liveRegion: error,
    child: Container(
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: error ? const Color(0xFFFBEDEA) : LimelyPalette.of(context).soft,
        borderRadius: BorderRadius.circular(14),
      ),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          if (error)
            const Icon(
              Icons.error_outline,
              size: 20,
              color: OnboardingTheme.error,
            )
          else
            const OnboardingIcon('info', size: 20),
          const SizedBox(width: 10),
          Expanded(
            child: Text(
              text,
              style: TextStyle(
                fontSize: 14,
                height: 1.4,
                color: error ? OnboardingTheme.error : OnboardingTheme.ink,
              ),
            ),
          ),
        ],
      ),
    ),
  );
}

class MealLink extends StatelessWidget {
  const MealLink(this.label, {required this.onPressed, super.key});
  final String label;
  final VoidCallback? onPressed;

  @override
  Widget build(BuildContext context) => TextButton(
    onPressed: onPressed,
    style: TextButton.styleFrom(
      foregroundColor: OnboardingTheme.ink,
      minimumSize: const Size(48, 46),
      padding: const EdgeInsets.symmetric(horizontal: 7),
      textStyle: const TextStyle(
        fontFamily: 'Figtree',
        fontSize: 14.5,
        fontWeight: FontWeight.w600,
        decoration: TextDecoration.underline,
        decorationColor: Color(0xFF9FB48C),
      ),
    ),
    child: Text(label),
  );
}

class MealChip extends StatelessWidget {
  const MealChip(
    this.label, {
    required this.onPressed,
    this.selected = false,
    super.key,
  });
  final String label;
  final bool selected;
  final VoidCallback? onPressed;

  @override
  Widget build(BuildContext context) => ChoiceChip(
    label: Text(label),
    selected: selected,
    showCheckmark: false,
    onSelected: onPressed == null ? null : (_) => onPressed!(),
    labelStyle: const TextStyle(
      fontFamily: 'Figtree',
      fontSize: 14.5,
      fontWeight: FontWeight.w600,
      color: OnboardingTheme.ink,
    ),
    backgroundColor: Colors.white,
    selectedColor: OnboardingTheme.lime,
    disabledColor: selected ? OnboardingTheme.lime : Colors.white,
    padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 9),
    side: BorderSide(
      color: selected ? OnboardingTheme.lime : LimelyPalette.of(context).border,
    ),
    shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14)),
  );
}

/// One food with its values. [controls] holds the amount and the actions.
class MealFoodCard extends StatelessWidget {
  const MealFoodCard({
    required this.name,
    required this.subtitle,
    required this.nutrients,
    required this.controls,
    super.key,
  });
  final String name, subtitle;
  final List<num?> nutrients;
  final Widget controls;

  @override
  Widget build(BuildContext context) => DaySurface(
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Expanded(
              flex: 2,
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(name, style: mealTitleStyle),
                  Text(subtitle, style: OnboardingTheme.hint),
                ],
              ),
            ),
            const SizedBox(width: 10),
            Expanded(
              child: Text(
                nutrients[0] == null
                    ? 'Kalori yok'
                    : '${_whole(nutrients[0]!)} kcal',
                textAlign: TextAlign.end,
                style: mealTitleStyle,
              ),
            ),
          ],
        ),
        const SizedBox(height: 6),
        Text(
          'Protein ${mealGrams(nutrients[1])} · Karb. ${mealGrams(nutrients[2])} · Yağ ${mealGrams(nutrients[3])}',
          style: OnboardingTheme.hint,
        ),
        const SizedBox(height: 8),
        controls,
      ],
    ),
  );
}

/// A catalogue food in the list. Nothing is chosen on the person's behalf: a
/// recognised food gets its values once they tap how much they ate.
class MealSelectionCard extends StatelessWidget {
  const MealSelectionCard({
    required this.selection,
    required this.onChanged,
    required this.onAmount,
    required this.onSearch,
    required this.onRemove,
    this.nutrients,
    this.candidates = const [],
    this.hint,
    this.onSplit,
    super.key,
  });
  final FoodSelection selection;

  /// Values confirmed by the server, when there are any.
  final List<num?>? nutrients;
  final List<FoodItem> candidates;
  final String? hint;
  final ValueChanged<FoodSelection>? onChanged;
  final ValueChanged<FoodItem>? onAmount;
  final VoidCallback? onSearch, onRemove, onSplit;

  @override
  Widget build(BuildContext context) {
    final food = selection.food;
    if (food != null && selection.hasAmount) return _chosen(food);
    final offered = food ?? (candidates.length == 1 ? candidates.single : null);
    final unknown = offered == null && candidates.isEmpty;
    final question = offered != null
        ? 'Ne kadar yedin?'
        : unknown
        ? 'Listemizde bulamadık, kalorisi toplama eklenmez.'
        : 'Hangisini yedin?';
    final sameName =
        offered?.name.toLowerCase() == selection.name.toLowerCase();
    final listed = offered == null
        ? null
        : sameName
        ? 'Listemizde: ${offered.preparationLabel}'
        : 'Listemizdeki adı: ${offered.name} · ${offered.preparationLabel}';
    final body = Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Text(selection.name, style: mealTitleStyle),
        if (listed != null) Text(listed, style: OnboardingTheme.hint),
        if (hint != null) Text(hint!, style: OnboardingTheme.hint),
        const SizedBox(height: 4),
        Text(
          question,
          style: OnboardingTheme.hint.copyWith(
            color: OnboardingTheme.ink,
            fontWeight: unknown ? FontWeight.w400 : FontWeight.w600,
          ),
        ),
        if (offered != null)
          Wrap(
            spacing: 7,
            children: [
              for (final portion in offered.portions.take(4))
                MealChip(
                  '${portion.label} · ${dayNumber(portion.grams)} g',
                  onPressed: onChanged == null
                      ? null
                      : () => onChanged!(
                          selection.choose(offered, portion: portion),
                        ),
                ),
              MealChip(
                'Gram yaz',
                onPressed: onAmount == null ? null : () => onAmount!(offered),
              ),
            ],
          )
        else if (!unknown)
          Wrap(
            spacing: 7,
            children: [
              for (final item in candidates.take(4))
                MealChip(
                  '${item.name} · ${item.preparationLabel}',
                  onPressed: onChanged == null
                      ? null
                      : () => onChanged!(selection.choose(item)),
                ),
            ],
          ),
        Wrap(
          alignment: WrapAlignment.spaceBetween,
          children: [
            MealLink(
              unknown ? 'Benzerini seç' : 'Başka yemek seç',
              onPressed: onSearch,
            ),
            if (onSplit != null)
              MealLink('İçindekilere ayır', onPressed: onSplit),
            MealLink('Çıkar', onPressed: onRemove),
          ],
        ),
      ],
    );
    if (!unknown) return DaySurface(child: body);
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: const Color(0xFFFFF9E3),
        borderRadius: BorderRadius.circular(19),
        border: Border.all(color: const Color(0xFFEBDDA6)),
      ),
      child: body,
    );
  }

  Widget _chosen(FoodItem food) {
    final portion = selection.portion;
    final amount = selection.portionAmount;
    void step(num value) => onChanged!(
      selection.choose(food, portion: portion, portionAmount: value),
    );
    return MealFoodCard(
      name: selection.name,
      subtitle: portion == null
          ? '${mealGrams(selection.grams)} · ${food.preparationLabel}'
          : 'yaklaşık ${mealGrams(selection.totalGrams)} · ${food.preparationLabel}',
      nutrients: nutrients ?? selection.nutrients,
      controls: Wrap(
        alignment: WrapAlignment.spaceBetween,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          if (portion != null)
            MealStepper(
              name: selection.name,
              label: portionText(portion, amount!),
              onLess: onChanged == null || amount <= 0.5
                  ? null
                  : () => step(amount - 0.5 < 0.5 ? 0.5 : amount - 0.5),
              onMore: onChanged == null ? null : () => step(amount + 0.5),
            ),
          Wrap(
            children: [
              MealLink(
                portion == null ? 'Miktarı değiştir' : 'Düzenle',
                onPressed: onAmount == null ? null : () => onAmount!(food),
              ),
              MealLink('Çıkar', onPressed: onRemove),
            ],
          ),
        ],
      ),
    );
  }
}

class MealStepper extends StatelessWidget {
  const MealStepper({
    required this.name,
    required this.label,
    required this.onLess,
    required this.onMore,
    super.key,
  });
  final String name, label;
  final VoidCallback? onLess, onMore;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: BoxDecoration(
      color: LimelyPalette.of(context).soft,
      borderRadius: BorderRadius.circular(15),
    ),
    child: Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        IconButton(
          tooltip: '$name azalt',
          onPressed: onLess,
          icon: const Icon(Icons.remove),
        ),
        ConstrainedBox(
          constraints: const BoxConstraints(minWidth: 72, maxWidth: 130),
          child: Semantics(
            liveRegion: true,
            child: Text(
              label,
              textAlign: TextAlign.center,
              style: const TextStyle(
                fontSize: 14.5,
                fontWeight: FontWeight.w700,
                color: OnboardingTheme.ink,
              ),
            ),
          ),
        ),
        IconButton(
          tooltip: '$name artır',
          onPressed: onMore,
          icon: const Icon(Icons.add),
        ),
      ],
    ),
  );
}

class MealFooter extends StatelessWidget {
  const MealFooter({
    required this.items,
    required this.onSave,
    this.busy = false,
    this.calculating = false,
    this.hint,
    this.error,
    this.errorAction,
    super.key,
  });

  /// The four values of every listed food; null means unknown.
  final List<List<num?>> items;
  final VoidCallback? onSave;
  final bool busy, calculating;
  final String? hint;

  /// Shown next to the button, where the person is looking when it fails.
  final String? error;
  final Widget? errorAction;

  @override
  Widget build(BuildContext context) {
    final totals = [
      for (var i = 0; i < 4; i++)
        items.every((row) => row[i] == null)
            ? null
            : items.fold<num>(0, (sum, row) => sum + (row[i] ?? 0)),
    ];
    final partial = items.any((row) => row[0] == null);
    return Column(
      mainAxisSize: MainAxisSize.min,
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (error != null) ...[
          MealNotice(error!, error: true),
          ?errorAction,
          const SizedBox(height: 10),
        ],
        if (items.isEmpty)
          const Text(
            'Eklediğin yemeklerin toplamı burada görünür.',
            style: OnboardingTheme.hint,
          )
        else
          Wrap(
            alignment: WrapAlignment.spaceBetween,
            crossAxisAlignment: WrapCrossAlignment.center,
            spacing: 10,
            children: [
              Text(
                totals[0] == null
                    ? 'Kalori henüz yok'
                    : '${partial ? 'En az ' : ''}${_whole(totals[0]!)} kcal',
                style: OnboardingTheme.heading(21),
              ),
              Text(
                'Protein ${mealGrams(totals[1])} · Karb. ${mealGrams(totals[2])} · Yağ ${mealGrams(totals[3])}',
                style: OnboardingTheme.hint.copyWith(fontSize: 13),
              ),
            ],
          ),
        if (hint != null) ...[
          const SizedBox(height: 4),
          Text(hint!, style: OnboardingTheme.hint.copyWith(fontSize: 13)),
        ],
        const SizedBox(height: 10),
        FilledButton(
          onPressed: busy ? null : onSave,
          child: busy
              ? const SizedBox.square(
                  dimension: 24,
                  child: CircularProgressIndicator(
                    strokeWidth: 3,
                    semanticsLabel: 'Öğün kaydediliyor',
                  ),
                )
              : Text(calculating ? 'Hesaplanıyor…' : 'Öğünü kaydet'),
        ),
      ],
    );
  }
}

/// Meal type, time and note, the same on both pages.
class MealDetails extends StatefulWidget {
  const MealDetails({
    required this.type,
    required this.time,
    required this.note,
    required this.enabled,
    required this.onType,
    required this.onTime,
    this.onNote,
    super.key,
  });
  final String type;
  final DateTime time;
  final TextEditingController note;
  final bool enabled;
  final ValueChanged<String> onType;
  final ValueChanged<DateTime> onTime;
  final ValueChanged<String>? onNote;
  @override
  State<MealDetails> createState() => _MealDetailsState();
}

class _MealDetailsState extends State<MealDetails> {
  late bool _noteOpen = widget.note.text.isNotEmpty;

  Future<void> _date() async {
    final old = widget.time;
    final date = await showDatePicker(
      context: context,
      initialDate: old,
      firstDate: DateTime(1),
      lastDate: DateTime(9999, 12, 31),
      helpText: 'Hangi gün yedin?',
    );
    if (!mounted || date == null || !widget.enabled) return;
    widget.onTime(
      DateTime(date.year, date.month, date.day, old.hour, old.minute),
    );
  }

  Future<void> _time() async {
    final old = widget.time;
    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(old),
      helpText: 'Saat kaçta yedin?',
      builder: (context, child) => MediaQuery(
        data: MediaQuery.of(context).copyWith(alwaysUse24HourFormat: true),
        child: child!,
      ),
    );
    if (!mounted || time == null || !widget.enabled) return;
    widget.onTime(
      DateTime(old.year, old.month, old.day, time.hour, time.minute),
    );
  }

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      Text('Hangi öğün?', style: OnboardingTheme.heading(18)),
      const SizedBox(height: 6),
      Wrap(
        spacing: 7,
        children: [
          for (final entry in mealTypeLabels.entries)
            MealChip(
              entry.value,
              selected: widget.type == entry.key,
              onPressed: widget.enabled ? () => widget.onType(entry.key) : null,
            ),
        ],
      ),
      const SizedBox(height: 6),
      Row(
        children: [
          Expanded(
            child: _Detail(
              icon: 'calendar',
              label: _dayText(widget.time),
              hint: 'Günü değiştir',
              onTap: widget.enabled ? _date : null,
            ),
          ),
          const SizedBox(width: 9),
          Expanded(
            child: _Detail(
              icon: 'clock',
              label:
                  '${widget.time.hour.toString().padLeft(2, '0')}:${widget.time.minute.toString().padLeft(2, '0')}',
              hint: 'Saati değiştir',
              onTap: widget.enabled ? _time : null,
            ),
          ),
        ],
      ),
      const SizedBox(height: 9),
      if (_noteOpen)
        TextFormField(
          controller: widget.note,
          enabled: widget.enabled,
          minLines: 2,
          maxLines: 4,
          maxLength: 2000,
          decoration: mealInput('Not'),
          onChanged: widget.onNote,
        )
      else
        _Detail(
          icon: 'pencil',
          label: 'Not ekle',
          onTap: widget.enabled ? () => setState(() => _noteOpen = true) : null,
        ),
    ],
  );
}

String _dayText(DateTime day) {
  final now = DateTime.now();
  bool same(DateTime other) =>
      day.year == other.year &&
      day.month == other.month &&
      day.day == other.day;
  if (same(now)) return 'Bugün';
  if (same(DateTime(now.year, now.month, now.day - 1))) return 'Dün';
  return '${day.day}.${day.month}.${day.year}';
}

class _Detail extends StatelessWidget {
  const _Detail({
    required this.icon,
    required this.label,
    required this.onTap,
    this.hint,
  });
  final String icon, label;
  final String? hint;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) => Semantics(
    hint: hint,
    child: OutlinedButton(
      onPressed: onTap,
      style: mealOutlineStyle().copyWith(
        backgroundColor: const WidgetStatePropertyAll(Colors.white),
        minimumSize: const WidgetStatePropertyAll(Size(0, 48)),
        side: WidgetStatePropertyAll(
          BorderSide(color: LimelyPalette.of(context).border),
        ),
        shape: WidgetStatePropertyAll(
          RoundedRectangleBorder(borderRadius: BorderRadius.circular(14)),
        ),
      ),
      child: Row(
        children: [
          OnboardingIcon(icon, size: 19),
          const SizedBox(width: 9),
          Expanded(child: Text(label)),
        ],
      ),
    ),
  );
}
