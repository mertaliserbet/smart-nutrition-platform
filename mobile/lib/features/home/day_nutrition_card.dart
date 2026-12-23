import 'package:flutter/material.dart';
import '../appearance/limely_palette.dart';
import '../nutrition/nutrition_plan_api.dart';
import '../onboarding/onboarding_theme.dart';
import '../personal_nutrition_targets/personal_nutrition_target_api.dart';
import '../personal_nutrition_targets/target_progress.dart';
import 'dashboard_data.dart';
import 'day_widgets.dart';

class DayProgress extends StatelessWidget {
  const DayProgress({
    required this.total,
    required this.target,
    required this.label,
    this.height = 7,
    this.energy = false,
    super.key,
  });

  /// Energy may have its own color; the other nutrients share one.
  final bool energy;
  final NutrientTotal? total;
  final EffectiveNutritionTarget target;
  final String label;
  final double height;

  @override
  Widget build(BuildContext context) {
    // Unknown items are never counted as zero, but the known part still
    // fills the bar; the real total can only be higher.
    final valid =
        total != null &&
        total!.known > 0 &&
        target.value != null &&
        !target.loading &&
        !target.failed;
    final ratio = valid
        ? (total!.value / target.value!).clamp(0, 1).toDouble()
        : 0.0;
    final palette = LimelyPalette.of(context);
    return Semantics(
      label: label,
      value: valid
          ? '${total!.missing > 0 ? 'En az ' : ''}${dayNumber(total!.value)} / ${dayNumber(target.value!)}'
          : 'İlerleme hesaplanamıyor',
      child: ClipRRect(
        borderRadius: BorderRadius.circular(20),
        child: SizedBox(
          height: height,
          child: Stack(
            children: [
              Positioned.fill(
                child: ColoredBox(
                  color: energy ? palette.energyTrack : palette.macroTrack,
                ),
              ),
              FractionallySizedBox(
                widthFactor: ratio,
                child: Container(
                  decoration: BoxDecoration(
                    borderRadius: BorderRadius.circular(20),
                    gradient: LinearGradient(
                      colors: energy ? palette.energy : palette.macro,
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class DayEnergyCard extends StatelessWidget {
  const DayEnergyCard({
    required this.meals,
    required this.plan,
    required this.targets,
    required this.onRetryMeals,
    required this.onRetryTargets,
    required this.onTargets,
    required this.day,
    super.key,
  });
  final AsyncSnapshot<DashboardMeals> meals;
  final AsyncSnapshot<NutritionPlanResponse?> plan;
  final AsyncSnapshot<PersonalNutritionTargetResponse> targets;
  final VoidCallback onRetryMeals, onRetryTargets, onTargets;
  final DateTime day;

  String _amount(
    NutrientTotal total,
    EffectiveNutritionTarget target,
    String unit,
  ) {
    if (total.missing > 0 && total.known == 0) return 'Bilinmiyor';
    final consumed = dayNumber(total.value);
    if (target.value == null || target.loading || target.failed) {
      return '$consumed $unit';
    }
    return '$consumed / ${dayNumber(target.value!)} $unit';
  }

  @override
  Widget build(BuildContext context) {
    final energyTarget = EffectiveNutritionTarget.resolve(
      'dailyCaloriesTargetKcal',
      targets,
      plan: plan,
      day: day,
    );
    final macroTargets = [
      for (final key in [
        'dailyProteinTargetGrams',
        'dailyCarbsTargetGrams',
        'dailyFatTargetGrams',
      ])
        EffectiveNutritionTarget.resolve(key, targets),
    ];
    final data = meals.data;
    final allTargets = [energyTarget, ...macroTargets];
    final noTargets = allTargets.every(
      (target) => !target.loading && !target.failed && target.value == null,
    );
    // Unknown calories would make any remaining amount wrong.
    final remaining =
        data == null ||
            data.calories.missing > 0 ||
            energyTarget.value == null ||
            energyTarget.loading ||
            energyTarget.failed
        ? null
        : (energyTarget.value! - data.calories.value).round();
    return DaySurface(
      label: 'Günlük hedeflerim',
      onTap: onTargets,
      key: const ValueKey('day-targets'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          LayoutBuilder(
            builder: (context, constraints) {
              final heading = Text(
                'Günlük enerji',
                style: OnboardingTheme.heading(18),
              );
              final amount = data == null
                  ? null
                  : Text(
                      _amount(data.calories, energyTarget, 'kcal'),
                      key: const ValueKey('day-calories'),
                      style: const TextStyle(
                        fontSize: 15,
                        fontWeight: FontWeight.w600,
                      ),
                    );
              if (amount == null) return heading;
              if (constraints.maxWidth < 310 ||
                  MediaQuery.textScalerOf(context).scale(1) > 1.3) {
                return Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [heading, const SizedBox(height: 8), amount],
                );
              }
              return Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  heading,
                  const SizedBox(width: 8),
                  Flexible(child: amount),
                ],
              );
            },
          ),
          const SizedBox(height: 12),
          if (meals.connectionState == ConnectionState.waiting)
            const LinearProgressIndicator(semanticsLabel: 'Öğünler yükleniyor')
          else if (meals.hasError) ...[
            Text(meals.error.toString()),
            TextButton(
              onPressed: onRetryMeals,
              child: const Text('Öğünleri yenile'),
            ),
          ] else if (data == null)
            const Text('Verilerini görmek için oturumun doğrulanmalıdır.')
          else ...[
            DayProgress(
              total: data.calories,
              target: energyTarget,
              label: 'Günlük enerji ilerlemesi',
              height: 12,
              energy: true,
            ),
            if (remaining != null) ...[
              const SizedBox(height: 10),
              Text(
                remaining > 0
                    ? '${dayNumber(remaining)} kcal kaldı'
                    : remaining == 0
                    ? 'Günlük hedefine ulaştın'
                    : 'Hedefinin ${dayNumber(-remaining)} kcal üzerindesin',
                key: const ValueKey('day-remaining'),
                style: const TextStyle(
                  fontSize: 15,
                  fontWeight: FontWeight.w600,
                ),
              ),
            ],
            if (!noTargets || data.records.isNotEmpty) ...[
              const SizedBox(height: 14),
              for (final (index, entry) in [
                (name: 'Protein', value: data.protein),
                (name: 'Karbonhidrat', value: data.carbs),
                (name: 'Yağ', value: data.fat),
              ].indexed) ...[
                _MacroRow(
                  name: entry.name,
                  amount: _amount(entry.value, macroTargets[index], 'g'),
                  total: entry.value,
                  target: macroTargets[index],
                ),
                if (index < 2) const SizedBox(height: 12),
              ],
            ],
            if (data.calories.missing > 0)
              Padding(
                padding: const EdgeInsets.only(top: 12),
                child: Text(
                  '${data.calories.missing} öğede kalori bilinmiyor; gerçek toplam daha yüksek olabilir.',
                  style: const TextStyle(
                    fontSize: 13,
                    color: OnboardingTheme.muted,
                  ),
                ),
              )
            else if ([
              data.protein,
              data.carbs,
              data.fat,
            ].any((value) => value.missing > 0))
              const Padding(
                padding: EdgeInsets.only(top: 12),
                child: Text(
                  'Bazı öğelerde protein, karbonhidrat veya yağ değeri bilinmiyor.',
                  style: TextStyle(fontSize: 13, color: OnboardingTheme.muted),
                ),
              ),
          ],
          if (energyTarget.loading ||
              macroTargets.any((value) => value.loading))
            const Padding(
              padding: EdgeInsets.only(top: 10),
              child: Text(
                'Hedef bilgisi yükleniyor…',
                style: TextStyle(fontSize: 13, color: OnboardingTheme.muted),
              ),
            )
          else if (energyTarget.failed ||
              macroTargets.any((value) => value.failed)) ...[
            const Text('Hedef bilgisi alınamadı.'),
            if (targets.hasError)
              TextButton(
                onPressed: onRetryTargets,
                child: const Text('Hedefleri yenile'),
              ),
          ] else if (noTargets) ...[
            const SizedBox(height: 10),
            const Text(
              'Hedef koyarsan gün içinde ne kadar kaldığını burada görürsün.',
              style: TextStyle(
                fontSize: 14,
                height: 1.4,
                color: OnboardingTheme.muted,
              ),
            ),
            const SizedBox(height: 12),
            DayTargetButton(onPressed: onTargets),
          ] else
            Padding(
              padding: const EdgeInsets.only(top: 12),
              child: Text(
                energyTarget.source != null &&
                        energyTarget.source != 'Kişisel hedef'
                    ? 'Enerji: ${energyTarget.source}${macroTargets.any((target) => target.value != null) ? ' · Makrolar: Kişisel hedefler' : ' · Makro hedefi belirlenmedi'}'
                    : 'Kişisel hedefler',
                style: const TextStyle(
                  fontSize: 12,
                  color: OnboardingTheme.muted,
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class _MacroRow extends StatelessWidget {
  const _MacroRow({
    required this.name,
    required this.amount,
    required this.total,
    required this.target,
  });
  final String name, amount;
  final NutrientTotal total;
  final EffectiveNutritionTarget target;

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, constraints) {
      final progress = DayProgress(
        total: total,
        target: target,
        label: '$name ilerlemesi',
      );
      if (constraints.maxWidth < 270 ||
          MediaQuery.textScalerOf(context).scale(1) > 1.3) {
        return Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Wrap(
              alignment: WrapAlignment.spaceBetween,
              spacing: 8,
              runSpacing: 4,
              children: [
                Text(
                  name,
                  style: const TextStyle(
                    fontSize: 14,
                    fontWeight: FontWeight.w600,
                  ),
                ),
                Text(
                  amount,
                  style: const TextStyle(
                    fontSize: 13,
                    color: OnboardingTheme.muted,
                  ),
                ),
              ],
            ),
            const SizedBox(height: 7),
            progress,
          ],
        );
      }
      return Row(
        children: [
          SizedBox(
            width: 96,
            child: Text(
              name,
              style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600),
            ),
          ),
          Expanded(child: progress),
          const SizedBox(width: 10),
          SizedBox(
            width: 87,
            child: Text(
              amount,
              textAlign: TextAlign.right,
              style: const TextStyle(
                fontSize: 13,
                color: OnboardingTheme.muted,
              ),
            ),
          ),
        ],
      );
    },
  );
}
