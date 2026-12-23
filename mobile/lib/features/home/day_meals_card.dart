import 'package:flutter/material.dart';

import '../appearance/limely_palette.dart';
import '../nutrition/meal_log_api.dart';
import '../nutrition/nutrition_plan_api.dart';
import '../onboarding/onboarding_theme.dart';
import 'dashboard_data.dart';
import 'day_widgets.dart';

/// Today's own records. Loading and errors are reported by the energy card.
class DayMealsCard extends StatelessWidget {
  const DayMealsCard({required this.meals, required this.onOpen, super.key});
  final AsyncSnapshot<DashboardMeals> meals;
  final ValueChanged<MealLog> onOpen;

  @override
  Widget build(BuildContext context) {
    final data = meals.data;
    if (data == null) return const SizedBox.shrink();
    final records = [...data.records]
      ..sort((a, b) => a.consumedAt.compareTo(b.consumedAt));
    return DaySurface(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Wrap(
            alignment: WrapAlignment.spaceBetween,
            crossAxisAlignment: WrapCrossAlignment.center,
            spacing: 8,
            children: [
              Text('Bugün yediklerim', style: OnboardingTheme.heading(18)),
              if (records.isNotEmpty)
                Text(
                  '${records.length} öğün',
                  style: const TextStyle(
                    fontSize: 14,
                    color: OnboardingTheme.muted,
                  ),
                ),
            ],
          ),
          const SizedBox(height: 8),
          if (records.isEmpty)
            const Text(
              'Bugün henüz öğün kaydın yok. Eklediğin öğünler burada sıralanır.',
              style: TextStyle(
                fontSize: 14,
                height: 1.4,
                color: OnboardingTheme.muted,
              ),
            ),
          for (final (index, meal) in records.indexed) ...[
            if (index > 0)
              Divider(height: 1, color: LimelyPalette.of(context).border),
            _MealRow(meal: meal, onTap: () => onOpen(meal)),
          ],
        ],
      ),
    );
  }
}

class _MealRow extends StatelessWidget {
  const _MealRow({required this.meal, required this.onTap});
  final MealLog meal;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final at = meal.consumedAt.toLocal();
    final time =
        '${at.hour.toString().padLeft(2, '0')}:${at.minute.toString().padLeft(2, '0')}';
    final calories = NutrientTotal.from(
      meal.items.map((item) => item.caloriesKcal),
    );
    final energy = Text(
      calories.known == 0
          ? 'Kalori bilinmiyor'
          : '${calories.missing > 0 ? 'En az ' : ''}${dayNumber(calories.value)} kcal',
      style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600),
    );
    final large = MediaQuery.textScalerOf(context).scale(1) > 1.3;
    return Semantics(
      button: true,
      child: InkWell(
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: 52),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 10),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text.rich(
                        TextSpan(
                          text:
                              nutritionMealLabels[meal.mealType] ??
                              meal.mealType,
                          style: const TextStyle(
                            fontSize: 16,
                            fontWeight: FontWeight.w700,
                          ),
                          children: [
                            TextSpan(
                              text: '  $time',
                              style: const TextStyle(
                                fontSize: 13,
                                fontWeight: FontWeight.w400,
                                color: OnboardingTheme.muted,
                              ),
                            ),
                          ],
                        ),
                      ),
                      Text(
                        meal.items.map((item) => item.displayName).join(', '),
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(
                          fontSize: 14,
                          height: 1.4,
                          color: OnboardingTheme.muted,
                        ),
                      ),
                      if (large) energy,
                    ],
                  ),
                ),
                if (!large) ...[const SizedBox(width: 10), energy],
                const SizedBox(width: 6),
                const OnboardingIcon('chevron-right', size: 18),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
