import 'package:flutter/material.dart';

import 'email_verification_page.dart';
import 'forgot_password_page.dart';
import 'login_page.dart';
import 'register_page.dart';
import 'auth_session.dart';
import 'session_status_page.dart';
import '../navigation/main_shell.dart';
import '../dietitians/dietitian_finder_page.dart';
import '../dietitians/client_connections_page.dart';
import 'web_panel_link.dart';
import '../personal_nutrition_targets/personal_nutrition_target_page.dart';
import '../health/device_health_page.dart';
import '../client_tasks/client_task_page.dart';
import '../lab_reports/lab_report_history_page.dart';
import '../onboarding/onboarding_page.dart';

/// Route arguments, build mode and unverified login responses grant no access.
class AuthGate extends StatefulWidget {
  const AuthGate({
    this.initialIndex = 0,
    this.child,
    this.showWelcome = false,
    super.key,
  });
  final int initialIndex;
  final Widget? child;
  final bool showWelcome;

  static Route<void> route(RouteSettings settings) {
    final page = switch (settings.name) {
      '/welcome' => const AuthGate(showWelcome: true),
      '/register' => const RegisterPage(),
      '/email-verification' => const EmailVerificationPage(),
      '/forgot-password' => const ForgotPasswordPage(),
      '/nutrition' => const AuthGate(initialIndex: 2),
      '/progress' => const AuthGate(initialIndex: 1),
      '/profile' => const AuthGate(initialIndex: 4),
      '/personal-nutrition-targets' => const AuthGate(
        child: PersonalNutritionTargetPage(),
      ),
      '/dietitians' => const AuthGate(child: DietitianFinderPage()),
      '/client-connections' => const AuthGate(child: ClientConnectionsPage()),
      '/lab-reports' => const AuthGate(child: LabReportHistoryPage()),
      '/dietitian-account' => const AuthGate(child: WebPanelPage()),
      '/device-health' => const AuthGate(child: DeviceHealthPage()),
      '/client-tasks' => const AuthGate(child: ClientTaskPage()),
      _ => const AuthGate(),
    };

    return MaterialPageRoute<void>(
      settings: settings,
      builder: (context) => page,
    );
  }

  @override
  State<AuthGate> createState() => _AuthGateState();
}

class _AuthGateState extends State<AuthGate> {
  Object? _continuity;
  Widget? _protected;
  @override
  Widget build(BuildContext context) {
    final session = AuthSessionScope.maybeOf(context);
    final account = session?.user;
    if (session?.accountContinuity != null &&
        account == null &&
        identical(_continuity, session!.accountContinuity) &&
        _protected != null) {
      return Stack(
        children: [
          Offstage(child: ExcludeFocus(child: _protected!)),
          SessionStatusPage(session: session),
        ],
      );
    }
    if (session == null || account == null) {
      _protected = null;
      _continuity = null;
      if (widget.showWelcome) {
        return OnboardingPage(
          onLogin: () =>
              Navigator.of(context).pushReplacementNamed<void, void>('/'),
        );
      }
      return const LoginPage();
    }
    if (_protected == null ||
        !identical(_continuity, session.accountContinuity)) {
      _continuity = session.accountContinuity;
      _protected = account.role != 'client'
          ? WebPanelPage(key: ValueKey(account.id), showSignOut: true)
          : widget.child ??
                MainShell(
                  initialIndex: widget.initialIndex,
                  onLogout: () => session.signOut(),
                );
    }
    return Stack(
      children: [
        Offstage(
          offstage: false,
          child: ExcludeFocus(excluding: false, child: _protected!),
        ),
      ],
    );
  }
}
