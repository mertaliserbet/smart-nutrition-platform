import 'package:flutter/material.dart';

import '../appearance/limely_palette.dart';
import '../notifications/notification_center.dart';
import '../onboarding/limely_mascot.dart';
import '../onboarding/onboarding_theme.dart';
import 'dashboard_data.dart';

/// Two decimals at most, so sums never show floating point leftovers.
String dayNumber(num value) {
  final parts = dashboardNumber(num.parse(value.toStringAsFixed(2))).split(',');
  parts[0] = parts[0].replaceAllMapped(
    RegExp(r'(\d)(?=(\d{3})+(?!\d))'),
    (match) => '${match[1]}.',
  );
  return parts.join(',');
}

class DaySurface extends StatelessWidget {
  const DaySurface({required this.child, this.onTap, this.label, super.key});
  final Widget child;
  final VoidCallback? onTap;
  final String? label;

  @override
  Widget build(BuildContext context) {
    final palette = LimelyPalette.of(context);
    return DecoratedBox(
      decoration: BoxDecoration(
        borderRadius: BorderRadius.circular(19),
        boxShadow: palette.cardShadow,
      ),
      child: Material(
        color: palette.card,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(19),
          side: BorderSide(color: palette.border),
        ),
        clipBehavior: Clip.antiAlias,
        child: Semantics(
          label: label,
          button: onTap == null ? null : true,
          child: InkWell(
            onTap: onTap,
            child: Padding(padding: const EdgeInsets.all(16), child: child),
          ),
        ),
      ),
    );
  }
}

class DayHeader extends StatelessWidget {
  const DayHeader({required this.day, this.name, this.onProfile, super.key});
  final DateTime day;
  final String? name;
  final VoidCallback? onProfile;

  @override
  Widget build(BuildContext context) {
    const months = [
      'OCAK',
      'ŞUBAT',
      'MART',
      'NİSAN',
      'MAYIS',
      'HAZİRAN',
      'TEMMUZ',
      'AĞUSTOS',
      'EYLÜL',
      'EKİM',
      'KASIM',
      'ARALIK',
    ];
    const days = [
      'PAZARTESİ',
      'SALI',
      'ÇARŞAMBA',
      'PERŞEMBE',
      'CUMA',
      'CUMARTESİ',
      'PAZAR',
    ];
    final displayName = name?.trim();
    // The account currently stores a full display name in one field. Keep
    // multiple given names, omitting the final (surname) word in this greeting.
    final nameParts = displayName?.split(RegExp(r'\s+')) ?? <String>[];
    final givenName = nameParts.length > 1
        ? nameParts.take(nameParts.length - 1).join(' ')
        : displayName;
    final initials = displayName == null || displayName.isEmpty
        ? '?'
        : displayName
              .split(RegExp(r'\s+'))
              .take(2)
              .map(
                (part) =>
                    part.characters.first.replaceAll('i', 'İ').toUpperCase(),
              )
              .join();
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        LayoutBuilder(
          builder: (context, constraints) => Row(
            children: [
              Image.asset(
                'assets/limely/logolar/limely-yazili-logo-renkli.png',
                width: constraints.maxWidth < 280 ? 100 : 140,
                height: 50,
                fit: BoxFit.contain,
                semanticLabel: 'Limely',
                filterQuality: FilterQuality.high,
              ),
              const Spacer(),
              const NotificationBell(),
              const SizedBox(width: 8),
              Semantics(
                label: 'Hesabım',
                button: true,
                child: Material(
                  color: LimelyPalette.of(context).avatar,
                  shape: const CircleBorder(),
                  child: InkWell(
                    customBorder: const CircleBorder(),
                    onTap: onProfile,
                    child: SizedBox.square(
                      dimension: 45,
                      child: Center(
                        child: ExcludeSemantics(
                          child: Text(
                            initials,
                            style: const TextStyle(
                              fontSize: 18,
                              fontWeight: FontWeight.w700,
                            ),
                          ),
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
        const SizedBox(height: 14),
        LayoutBuilder(
          builder: (context, constraints) {
            final largeText =
                MediaQuery.textScalerOf(context).scale(1) > 1.3 ||
                constraints.maxWidth < 280;
            final copy = Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  '${day.day} ${months[day.month - 1]} · ${days[day.weekday - 1]}',
                  style: const TextStyle(
                    fontSize: 13,
                    fontWeight: FontWeight.w700,
                    color: OnboardingTheme.muted,
                  ),
                ),
                const SizedBox(height: 6),
                Text(
                  'Günün, senin\nritminde.',
                  style: OnboardingTheme.heading(28),
                ),
                const SizedBox(height: 6),
                Text(
                  givenName == null || givenName.isEmpty
                      ? 'Bugün kendine iyi gelecek bir adım seç.'
                      : '$givenName, bugün kendine iyi gelecek bir adım seç.',
                  style: const TextStyle(
                    fontSize: 14,
                    height: 1.4,
                    color: OnboardingTheme.muted,
                  ),
                ),
              ],
            );
            if (largeText) return copy;
            return Row(
              children: [
                Expanded(child: copy),
                const SizedBox(width: 4),
                const LimelyMascot(size: 116, animated: true),
              ],
            );
          },
        ),
        const SizedBox(height: 16),
      ],
    );
  }
}

class DayMealActions extends StatelessWidget {
  const DayMealActions({required this.onAdd, super.key});
  final VoidCallback onAdd;

  @override
  Widget build(BuildContext context) => FilledButton(
    style: FilledButton.styleFrom(
      backgroundColor: OnboardingTheme.ink,
      foregroundColor: OnboardingTheme.background,
      minimumSize: const Size(double.infinity, 58),
      padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 13),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(17)),
    ),
    onPressed: onAdd,
    child: const Row(
      children: [
        Icon(Icons.add_rounded, size: 32),
        SizedBox(width: 12),
        Expanded(
          child: Text(
            'Öğün ekle',
            style: TextStyle(fontSize: 21, fontWeight: FontWeight.w700),
          ),
        ),
      ],
    ),
  );
}

/// The one lime call to action used by cards that still need a target.
class DayTargetButton extends StatelessWidget {
  const DayTargetButton({
    required this.onPressed,
    this.compact = false,
    super.key,
  });
  final VoidCallback? onPressed;
  final bool compact;

  @override
  Widget build(BuildContext context) => FilledButton(
    style: FilledButton.styleFrom(
      backgroundColor: OnboardingTheme.lime,
      foregroundColor: OnboardingTheme.ink,
      minimumSize: compact
          ? const Size(0, 44)
          : const Size(double.infinity, 48),
      padding: EdgeInsets.symmetric(horizontal: compact ? 11 : 16, vertical: 9),
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(compact ? 13 : 16),
      ),
    ),
    onPressed: onPressed,
    child: Text(
      'Hedef belirle',
      textAlign: TextAlign.center,
      style: TextStyle(
        fontSize: compact ? 14 : 16,
        fontWeight: FontWeight.w700,
      ),
    ),
  );
}
