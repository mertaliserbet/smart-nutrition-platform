import 'package:flutter/material.dart';
import '../appearance/limely_palette.dart';
import '../food_analyses/food_analysis_page.dart';
import '../onboarding/onboarding_theme.dart';
import 'manual_meal_log_page.dart';
import 'meal_log_api.dart';

Future<bool?> openMealEntry(BuildContext context, {MealLogApi? api}) async {
  final photo = await showModalBottomSheet<bool>(
    context: context,
    useSafeArea: true,
    isScrollControlled: true,
    backgroundColor: OnboardingTheme.background,
    builder: (_) => Theme(
      data: OnboardingTheme.data,
      child: const Material(
        type: MaterialType.transparency,
        child: _MealEntrySheet(),
      ),
    ),
  );
  if (!context.mounted || photo == null) return null;
  return Navigator.of(context).push<bool>(
    MaterialPageRoute(
      builder: (_) =>
          photo ? FoodAnalysisPage(mealApi: api) : ManualMealLogPage(api: api),
    ),
  );
}

class _MealEntrySheet extends StatelessWidget {
  const _MealEntrySheet();

  @override
  Widget build(BuildContext context) => SafeArea(
    top: false,
    child: SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(20, 26, 20, 16),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text('Öğününü nasıl ekleyelim?', style: OnboardingTheme.heading(24)),
          const SizedBox(height: 16),
          _EntryOption(
            icon: 'image',
            title: 'Fotoğrafla ekle',
            description: 'Çek ya da galeriden seç. Sonucu sen onaylarsın.',
            onTap: () => Navigator.pop(context, true),
          ),
          const SizedBox(height: 10),
          _EntryOption(
            icon: 'pencil',
            title: 'Kendin yaz',
            description: 'Yemeğini ara, miktarını seç.',
            onTap: () => Navigator.pop(context, false),
          ),
          const SizedBox(height: 8),
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Vazgeç'),
          ),
        ],
      ),
    ),
  );
}

class _EntryOption extends StatelessWidget {
  const _EntryOption({
    required this.icon,
    required this.title,
    required this.description,
    required this.onTap,
  });
  final String icon, title, description;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(20),
      side: const BorderSide(color: OnboardingTheme.border),
    ),
    clipBehavior: Clip.antiAlias,
    child: ListTile(
      contentPadding: const EdgeInsets.symmetric(horizontal: 14, vertical: 8),
      leading: CircleAvatar(
        radius: 23,
        backgroundColor: LimelyPalette.of(context).soft,
        child: OnboardingIcon(icon, size: 24),
      ),
      title: Text(
        title,
        style: const TextStyle(
          fontSize: 17,
          fontWeight: FontWeight.w700,
          color: OnboardingTheme.ink,
        ),
      ),
      subtitle: Text(
        description,
        style: const TextStyle(
          fontSize: 14,
          height: 1.4,
          color: OnboardingTheme.muted,
        ),
      ),
      onTap: onTap,
    ),
  );
}
