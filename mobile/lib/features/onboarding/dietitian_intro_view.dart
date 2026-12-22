import 'package:flutter/material.dart';

import '../auth/limely_auth_widgets.dart';
import 'limely_mascot.dart';
import 'onboarding_controls.dart';
import 'onboarding_theme.dart';

/// Tells dietitians how to start: a normal account first, then the application.
class DietitianIntroView extends StatelessWidget {
  const DietitianIntroView({
    required this.onBack,
    required this.onCreateAccount,
    required this.onLogin,
    super.key,
  });
  final VoidCallback onBack;
  final VoidCallback onCreateAccount;
  final VoidCallback onLogin;

  static const _steps = [
    ('Hesabını oluştur', 'Herkes gibi e-postanla kayıt ol.'),
    ('Diyetisyen başvurunu gönder', 'Profilinden başlat, mesleki bilgini yaz.'),
    (
      'Danışanlarınla bağlan',
      'Onaylanınca seni adınla bulurlar, takibi web panelinden yaparsın.',
    ),
  ];

  @override
  Widget build(BuildContext context) {
    final height = MediaQuery.sizeOf(context).height;
    // Text and system bars need about 600 px; the mascot shares the rest.
    final mascot = ((height - 600) * .7).clamp(0.0, 210.0);
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, result) {
        if (!didPop) onBack();
      },
      child: LimelyAuthLayout(
        onBack: onBack,
        backKey: const ValueKey('onboarding-back'),
        children: [
          const Spacer(),
          if (mascot >= 80)
            Center(
              child: LimelyMascot(size: mascot, pose: 'goz-kirpma', halo: true),
            ),
          const SizedBox(height: 12),
          Semantics(
            header: true,
            child: Text(
              'Danışanlarınla\nLimely’de buluş',
              textAlign: TextAlign.center,
              style: OnboardingTheme.heading(30),
            ),
          ),
          const SizedBox(height: 10),
          const Text(
            'Tek hesapla hem mesleğin\nhem kendi beslenmen.',
            textAlign: TextAlign.center,
            style: OnboardingTheme.body,
          ),
          const SizedBox(height: 16),
          const Spacer(),
          for (final (index, (title, text)) in _steps.indexed)
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: OnboardingInfoCard(
                leading: Text(
                  '${index + 1}',
                  textScaler: TextScaler.noScaling,
                  style: const TextStyle(
                    fontSize: 18,
                    fontWeight: FontWeight.w800,
                    color: OnboardingTheme.ink,
                  ),
                ),
                title: title,
                text: text,
                padding: height < 700 ? 8 : 13,
              ),
            ),
          const SizedBox(height: 8),
          FilledButton(
            key: const ValueKey('onboarding-dietitian-account'),
            onPressed: onCreateAccount,
            child: const Text('Hesabımı oluştur', textAlign: TextAlign.center),
          ),
          OnboardingLoginLink(onLogin: onLogin),
        ],
      ),
    );
  }
}
