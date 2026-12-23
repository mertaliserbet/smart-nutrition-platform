import 'package:flutter/material.dart';

import '../onboarding/onboarding_theme.dart';
import 'appearance_controller.dart';
import 'limely_palette.dart';

/// Three dots that show a palette at a glance.
class PaletteSwatch extends StatelessWidget {
  const PaletteSwatch(this.palette, {this.size = 20, super.key});
  final LimelyPalette palette;
  final double size;

  @override
  Widget build(BuildContext context) {
    final colors = [OnboardingTheme.ink, palette.energy.last, palette.water];
    return SizedBox(
      width: size * 2.2,
      height: size,
      child: Stack(
        children: [
          for (final (index, color) in colors.indexed)
            Positioned(
              left: index * size * .6,
              child: Container(
                width: size,
                height: size,
                decoration: BoxDecoration(
                  color: color,
                  shape: BoxShape.circle,
                  border: Border.all(color: Colors.white, width: 1.5),
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class AppearancePicker extends StatefulWidget {
  const AppearancePicker({super.key});

  @override
  State<AppearancePicker> createState() => _AppearancePickerState();
}

class _AppearancePickerState extends State<AppearancePicker> {
  bool _notSaved = false;

  Future<void> _choose(LimelyPalette palette) async {
    final saved = await AppearanceScope.maybeOf(context)?.choose(palette);
    if (mounted) setState(() => _notSaved = saved != true);
  }

  @override
  Widget build(BuildContext context) {
    final current = LimelyPalette.of(context);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        for (final palette in LimelyPalette.values)
          Padding(
            padding: const EdgeInsets.only(bottom: 10),
            child: _PaletteOption(
              palette: palette,
              selected: palette == current,
              onTap: () => _choose(palette),
            ),
          ),
        if (_notSaved)
          Semantics(
            liveRegion: true,
            child: const Text(
              'Seçimin kaydedilemedi. Uygulamayı yeniden açtığında eski renkler gelebilir.',
              style: OnboardingTheme.hint,
            ),
          ),
      ],
    );
  }
}

class _PaletteOption extends StatelessWidget {
  const _PaletteOption({
    required this.palette,
    required this.selected,
    required this.onTap,
  });
  final LimelyPalette palette;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => MergeSemantics(
    child: Semantics(
      inMutuallyExclusiveGroup: true,
      checked: selected,
      child: Material(
        color: Colors.white,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(18),
          side: BorderSide(
            color: selected ? OnboardingTheme.ink : palette.border,
            width: selected ? 2 : 1,
          ),
        ),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          key: ValueKey('palette-${palette.name}'),
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.all(14),
            child: Row(
              children: [
                PaletteSwatch(palette, size: 28),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        palette == LimelyPalette.classic
                            ? '${palette.label} (varsayılan)'
                            : palette.label,
                        style: const TextStyle(
                          fontSize: 15,
                          fontWeight: FontWeight.w700,
                        ),
                      ),
                      const SizedBox(height: 3),
                      Text(
                        palette.description,
                        style: const TextStyle(
                          fontSize: 13,
                          height: 1.4,
                          color: OnboardingTheme.muted,
                        ),
                      ),
                    ],
                  ),
                ),
                const SizedBox(width: 10),
                SizedBox.square(
                  dimension: 22,
                  child: selected
                      ? const OnboardingIcon('check', size: 22)
                      : null,
                ),
              ],
            ),
          ),
        ),
      ),
    ),
  );
}
