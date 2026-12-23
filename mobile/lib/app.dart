import 'dart:async';
import 'package:flutter/material.dart';

import 'core/theme/app_theme.dart';
import 'features/appearance/appearance_controller.dart';
import 'features/auth/auth_gate.dart';
import 'features/auth/auth_session.dart';
import 'features/auth/session_status_page.dart';
import 'features/onboarding/starter_draft.dart';

class SmartNutritionApp extends StatefulWidget {
  const SmartNutritionApp({this.session, super.key});
  final AuthSession? session;

  @override
  State<SmartNutritionApp> createState() => _SmartNutritionAppState();
}

class _SmartNutritionAppState extends State<SmartNutritionApp>
    with WidgetsBindingObserver {
  late final _session = widget.session ?? AuthSession();
  late final _appearance = AppearanceController(_session);
  bool _hasAuthenticated = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    unawaited(_session.initialize());
    // Reading erases an expired draft even if its owner never signs in here.
    const StarterDraftStore().read().ignore();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) {
      _session.checkExpiry();
      unawaited(_session.refreshUser());
    }
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _appearance.dispose();
    if (widget.session == null) _session.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AuthSessionScope(
      session: _session,
      child: AppearanceScope(
        controller: _appearance,
        child: ListenableBuilder(
          listenable: _session,
          builder: (context, child) {
            final authenticated = _session.isAuthenticated;
            if (authenticated) _hasAuthenticated = true;
            return MaterialApp(
              // Preserve an existing Navigator only across a verified account's
              // temporary reauthentication. Logout/account loss replaces its key.
              key: ValueKey(
                _session.accountContinuity ??
                    (authenticated, _session.hasEndedSession),
              ),
              title: 'Smart Nutrition',
              debugShowCheckedModeBanner: false,
              theme: AppTheme.light,
              darkTheme: AppTheme.dark,
              themeMode: ThemeMode.system,
              builder: (context, child) => Stack(
                children: [
                  Offstage(
                    offstage: _session.isBlocking,
                    child: ExcludeFocus(
                      excluding: _session.isBlocking,
                      child: TickerMode(
                        enabled: !_session.isBlocking,
                        child: child!,
                      ),
                    ),
                  ),
                  if (_session.isBlocking) SessionStatusPage(session: _session),
                ],
              ),
              onGenerateRoute: AuthGate.route,
              // Resolve startup/deep links through the same public route allowlist.
              onGenerateInitialRoutes: (name) =>
                  authenticated || _hasAuthenticated || _session.hasEndedSession
                  ? [AuthGate.route(const RouteSettings(name: '/'))]
                  : [
                      // Public entry pages must have a safe login route to return to.
                      if (const [
                        '/register',
                        '/email-verification',
                        '/forgot-password',
                      ].contains(name))
                        AuthGate.route(const RouteSettings(name: '/')),
                      AuthGate.route(
                        RouteSettings(name: name == '/' ? '/welcome' : name),
                      ),
                    ],
            );
          },
        ),
      ),
    );
  }
}
