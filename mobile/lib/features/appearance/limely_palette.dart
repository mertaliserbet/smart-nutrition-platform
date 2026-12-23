import 'package:flutter/material.dart';

import '../onboarding/onboarding_theme.dart';
import 'appearance_controller.dart';

/// The colors a person can choose. [name] is stored on the device, so existing
/// values must not be renamed.
enum LimelyPalette {
  classic(
    label: 'Klasik',
    description: 'Limely’nin alışık olduğun yeşilleri.',
    card: Color(0xB3FFFFFF),
    border: OnboardingTheme.border,
    soft: OnboardingTheme.soft,
    avatar: Color(0xFFE1EDD3),
    badge: OnboardingTheme.error,
    energy: [Color(0xFF83B977), OnboardingTheme.lime],
    energyTrack: OnboardingTheme.border,
    macro: [Color(0xFF83B977), OnboardingTheme.lime],
    macroTrack: OnboardingTheme.border,
    water: OnboardingTheme.soft,
    waterDivider: Color(0xFFCCDDC0),
    bottleSuffix: '',
  ),
  balanced(
    label: 'Dengeli',
    description: 'Enerji limon sarısı, su mavi.',
    card: Colors.white,
    border: Color(0xFFDDE5D3),
    soft: Color(0xFFE3EDD5),
    avatar: Color(0xFFFAEDC2),
    badge: OnboardingTheme.error,
    energy: [Color(0xFFF4C542), Color(0xFFF4C542)],
    energyTrack: Color(0xFFFAEDC2),
    macro: [Color(0xFF84B96F), Color(0xFF84B96F)],
    macroTrack: Color(0xFFE3EDD5),
    water: Color(0xFFE2F0F4),
    waterDivider: Color(0xFFBFDCE4),
    bottleSuffix: '-mavi',
    cardShadow: _shadow,
  ),
  purple(
    label: 'Morlu',
    description: 'Enerji mor, su lila.',
    card: Colors.white,
    border: Color(0xFFE2DFEA),
    soft: Color(0xFFEEE9FA),
    avatar: Color(0xFFE7E0F7),
    badge: Color(0xFF6E50BC),
    energy: [Color(0xFF8468CC), Color(0xFF8468CC)],
    energyTrack: Color(0xFFE7E0F7),
    macro: [Color(0xFF84B96F), Color(0xFF84B96F)],
    macroTrack: Color(0xFFE3EDD5),
    water: Color(0xFFEEE9FA),
    waterDivider: Color(0xFFD3C8EF),
    bottleSuffix: '-lila',
    cardShadow: _shadow,
  );

  const LimelyPalette({
    required this.label,
    required this.description,
    required this.card,
    required this.border,
    required this.soft,
    required this.avatar,
    required this.badge,
    required this.energy,
    required this.energyTrack,
    required this.macro,
    required this.macroTrack,
    required this.water,
    required this.waterDivider,
    required this.bottleSuffix,
    this.cardShadow = const [],
  });

  static const _shadow = [
    BoxShadow(color: Color(0x12203B2F), blurRadius: 12, offset: Offset(0, 3)),
  ];

  final String label, description, bottleSuffix;
  final Color card, border, soft, avatar, badge;
  final Color energyTrack, macroTrack, water, waterDivider;

  /// Start and end of the filled part of a progress bar.
  final List<Color> energy, macro;
  final List<BoxShadow> cardShadow;

  static LimelyPalette of(BuildContext context) =>
      AppearanceScope.maybeOf(context)?.palette ?? classic;
}
