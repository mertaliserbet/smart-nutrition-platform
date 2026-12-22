import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../auth/limely_auth_widgets.dart';
import '../auth/register_page.dart';
import '../auth/registration_api.dart';

import 'dietitian_intro_view.dart';
import 'limely_mascot.dart';
import 'onboarding_theme.dart';
import 'onboarding_controls.dart';
import 'starter_draft.dart';
import 'starter_suggestion.dart';
import 'welcome_view.dart';

enum _Step { welcome, goal, details, summary, account }

/// Answers stay in memory until registration succeeds. Only the start weight and
/// an accepted suggestion are then kept for the new account's first login.
class OnboardingPage extends StatefulWidget {
  const OnboardingPage({
    required this.onLogin,
    this.registrationApi,
    super.key,
  });
  final VoidCallback onLogin;
  final RegistrationApi? registrationApi;

  @override
  State<OnboardingPage> createState() => _OnboardingPageState();
}

class _OnboardingPageState extends State<OnboardingPage>
    with SingleTickerProviderStateMixin {
  final _form = GlobalKey<FormState>();
  final _age = TextEditingController();
  final _height = TextEditingController();
  final _weight = TextEditingController();
  final _ageFocus = FocusNode();
  final _heightFocus = FocusNode();
  final _weightFocus = FocusNode();
  final _scroll = ScrollController();
  late final _transition = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 200),
    value: 1,
  );
  _Step _step = _Step.welcome;

  /// Dietitians go from their own page straight to the account step.
  bool _dietitian = false;
  IntroGoal _goal = IntroGoal.balanced;
  IntroActivity _activity = IntroActivity.moderate;
  IntroSex? _sex;
  bool _sexMissing = false;
  bool _suggestionAccepted = false;
  final _sexSection = GlobalKey();

  double get _weightKg =>
      double.parse(_weight.text.trim().replaceAll(',', '.'));

  StarterSuggestion get _suggestion => StarterSuggestion.calculate(
    goal: _goal,
    activity: _activity,
    sex: _sex!,
    age: int.parse(_age.text.trim()),
    heightCm: int.parse(_height.text.trim()),
    weightKg: _weightKg,
  );

  @override
  void dispose() {
    for (final controller in [_age, _height, _weight]) {
      controller.dispose();
    }
    for (final focus in [_ageFocus, _heightFocus, _weightFocus]) {
      focus.dispose();
    }
    _scroll.dispose();
    _transition.dispose();
    super.dispose();
  }

  void _go(_Step step) {
    FocusScope.of(context).unfocus();
    if (_scroll.hasClients) _scroll.jumpTo(0);
    setState(() => _step = step);
    if (MediaQuery.disableAnimationsOf(context)) {
      _transition.value = 1;
    } else {
      _transition.forward(from: 0);
    }
  }

  void _back() => _go(_Step.values[_step.index - 1]);

  void _showDietitian(bool value) {
    _dietitian = value;
    _go(_Step.welcome);
  }

  void _review() {
    final valid = _form.currentState!.validate();
    setState(() => _sexMissing = _sex == null);
    if (valid && _sex != null) {
      _go(_Step.summary);
    } else if (valid) {
      FocusScope.of(context).unfocus();
      Scrollable.ensureVisible(_sexSection.currentContext!);
    } else if (_validateInteger(_age.text, 18, 120, 'Yaş') != null) {
      _ageFocus.requestFocus();
    } else if (_validateInteger(_height.text, 100, 250, 'Boy') != null) {
      _heightFocus.requestFocus();
    } else {
      _weightFocus.requestFocus();
    }
  }

  void _createAccount({required bool acceptSuggestion}) {
    _suggestionAccepted = acceptSuggestion;
    _go(_Step.account);
  }

  Future<void> _keepForFirstLogin(String email) {
    final suggestion = _suggestionAccepted ? _suggestion : null;
    return const StarterDraftStore().write(
      StarterDraft(
        email: email,
        weightKg: _weightKg,
        recordedAt: DateTime.now(),
        caloriesKcal: suggestion?.caloriesKcal,
        waterMl: suggestion?.waterMl,
      ),
    );
  }

  // Input limits reproduce the supplied HTML, not a medical recommendation.
  static String? _validateInteger(
    String? value,
    int minimum,
    int maximum,
    String label,
  ) {
    final text = value?.trim() ?? '';
    if (text.isEmpty) return '$label bilgisini gir.';
    final number = RegExp(r'^\d+$').hasMatch(text) ? int.tryParse(text) : null;
    if (number == null || number < minimum || number > maximum) {
      return '$minimum–$maximum arasında bir tam sayı gir.';
    }
    return null;
  }

  static String? _validateWeight(String? value) {
    final text = value?.trim() ?? '';
    if (text.isEmpty) return 'Kilo bilgisini gir.';
    final number = RegExp(r'^\d+(?:[.,]\d)?$').hasMatch(text)
        ? double.tryParse(text.replaceAll(',', '.'))
        : null;
    if (number == null || !number.isFinite || number < 25 || number > 400) {
      return '25–400 kg arasında, en fazla bir ondalıklı değer gir.';
    }
    return null;
  }

  @override
  Widget build(BuildContext context) {
    if (_step == _Step.account) {
      return RegisterPage(
        onBack: _dietitian ? () => _go(_Step.welcome) : _back,
        onLogin: widget.onLogin,
        onRegistered: _dietitian ? null : _keepForFirstLogin,
        progress: _dietitian ? 0 : 4,
        registrationApi: widget.registrationApi,
      );
    }
    if (_step == _Step.summary) {
      return PopScope(
        canPop: false,
        onPopInvokedWithResult: (didPop, result) {
          if (!didPop) _back();
        },
        child: LimelyAuthLayout(
          onBack: _back,
          backKey: const ValueKey('onboarding-back'),
          progress: 3,
          children: _summary(),
        ),
      );
    }
    if (_step == _Step.welcome) {
      return Theme(
        data: OnboardingTheme.data,
        child: FadeTransition(
          opacity: _transition,
          child: _dietitian
              ? DietitianIntroView(
                  onBack: () => _showDietitian(false),
                  onCreateAccount: () => _go(_Step.account),
                  onLogin: widget.onLogin,
                )
              : WelcomeView(
                  onStart: () => _go(_Step.goal),
                  onLogin: widget.onLogin,
                  onDietitian: () => _showDietitian(true),
                ),
        ),
      );
    }
    return _introduction(context);
  }

  Widget _introduction(BuildContext context) => Theme(
    data: OnboardingTheme.data,
    child: AnnotatedRegion<SystemUiOverlayStyle>(
      value: const SystemUiOverlayStyle(
        statusBarColor: Colors.transparent,
        statusBarBrightness: Brightness.light,
        statusBarIconBrightness: Brightness.dark,
        systemNavigationBarColor: OnboardingTheme.background,
        systemNavigationBarIconBrightness: Brightness.dark,
      ),
      child: PopScope(
        canPop: false,
        onPopInvokedWithResult: (didPop, result) {
          if (!didPop) _back();
        },
        child: Scaffold(
          body: SafeArea(
            child: LayoutBuilder(
              builder: (context, constraints) {
                // Android can deliver a zero-sized viewport before its first metrics.
                if (constraints.maxWidth <= 40 || constraints.maxHeight <= 0) {
                  return const SizedBox.shrink();
                }
                final width = math.min(440.0, constraints.maxWidth - 40);
                return SingleChildScrollView(
                  controller: _scroll,
                  keyboardDismissBehavior:
                      ScrollViewKeyboardDismissBehavior.onDrag,
                  padding: const EdgeInsets.fromLTRB(20, 16, 20, 20),
                  child: Center(
                    child: SizedBox(
                      width: width,
                      child: ConstrainedBox(
                        constraints: BoxConstraints(
                          minHeight: math.max(0, constraints.maxHeight - 36),
                        ),
                        child: IntrinsicHeight(
                          child: FadeTransition(
                            opacity: _transition,
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.stretch,
                              children: [
                                _header(),
                                _progress(),
                                ...switch (_step) {
                                  _Step.goal => _goals(),
                                  _Step.details => _details(),
                                  _ => const [],
                                },
                              ],
                            ),
                          ),
                        ),
                      ),
                    ),
                  ),
                );
              },
            ),
          ),
        ),
      ),
    ),
  );

  Widget _header() => SizedBox(
    height: 52,
    child: Stack(
      alignment: Alignment.center,
      children: [
        Semantics(
          label: 'Limely',
          image: true,
          child: Image.asset(
            'assets/limely/logolar/limely-yazili-logo-renkli.png',
            width: 152,
            cacheWidth: 600,
            filterQuality: FilterQuality.high,
            excludeFromSemantics: true,
          ),
        ),
        Align(
          alignment: Alignment.centerLeft,
          child: IconButton(
            key: const ValueKey('onboarding-back'),
            onPressed: _back,
            tooltip: 'Önceki ekrana dön',
            icon: const OnboardingIcon('arrow-left', size: 28),
            constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
          ),
        ),
      ],
    ),
  );

  Widget _progress() => Semantics(
    label: 'Tanışma adımı ${_step.index} / 4',
    child: Padding(
      padding: const EdgeInsets.only(top: 20, bottom: 26),
      child: Row(
        children: [
          for (var i = 0; i < 4; i++) ...[
            if (i > 0) const SizedBox(width: 6),
            Expanded(
              child: Container(
                height: 6,
                decoration: BoxDecoration(
                  color: i < _step.index
                      ? OnboardingTheme.lime
                      : const Color(0xFFE3ECD9),
                  borderRadius: BorderRadius.circular(20),
                ),
              ),
            ),
          ],
        ],
      ),
    ),
  );

  Widget _intro(String title, String subtitle, {bool measurement = false}) =>
      Row(
        children: [
          LimelyMascot(size: 116, pose: measurement ? 'olcum' : 'merhaba'),
          const SizedBox(width: 6),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Semantics(
                  header: true,
                  child: Text(title, style: OnboardingTheme.heading(30)),
                ),
                const SizedBox(height: 10),
                Text(subtitle, style: OnboardingTheme.body),
              ],
            ),
          ),
        ],
      );

  List<Widget> _goals() => [
    _intro('Sana nasıl\neşlik edelim?', 'Hedefini birlikte belirleyelim.'),
    const SizedBox(height: 22),
    for (final goal in IntroGoal.values) ...[
      OnboardingChoiceCard(
        key: ValueKey('onboarding-goal-${goal.name}'),
        label: goal.label,
        icon: goal.icon,
        selected: _goal == goal,
        onTap: () => setState(() => _goal = goal),
      ),
      const SizedBox(height: 10),
    ],
    const SizedBox(height: 6),
    const OnboardingHint('Hedefin zamanla değişebilir.'),
    const SizedBox(height: 24),
    const Spacer(),
    FilledButton(
      key: const ValueKey('onboarding-goal-next'),
      onPressed: () => _go(_Step.details),
      child: const Text('Devam et'),
    ),
    const SizedBox(height: 12),
  ];

  List<Widget> _details() => [
    _intro(
      'Seni biraz\ntanıyalım.',
      'Başlangıcını sana göre hazırlayalım.',
      measurement: true,
    ),
    const SizedBox(height: 22),
    Form(
      key: _form,
      child: Column(
        children: [
          OnboardingNumberField(
            name: 'age',
            label: 'Yaşın',
            icon: 'calendar-days',
            hint: 'Yaşını yaz',
            controller: _age,
            focusNode: _ageFocus,
            onSubmitted: () => _heightFocus.requestFocus(),
            validator: (value) => _validateInteger(value, 18, 120, 'Yaş'),
          ),
          const SizedBox(height: 10),
          OnboardingNumberField(
            name: 'height',
            label: 'Boyun',
            icon: 'height',
            hint: 'Boyunu yaz',
            unit: 'cm',
            controller: _height,
            focusNode: _heightFocus,
            onSubmitted: () => _weightFocus.requestFocus(),
            validator: (value) => _validateInteger(value, 100, 250, 'Boy'),
          ),
          const SizedBox(height: 10),
          OnboardingNumberField(
            name: 'weight',
            label: 'Kilon',
            icon: 'body-scale',
            hint: 'Kilonu yaz',
            unit: 'kg',
            decimal: true,
            controller: _weight,
            focusNode: _weightFocus,
            onSubmitted: _review,
            validator: _validateWeight,
          ),
        ],
      ),
    ),
    const SizedBox(height: 24),
    Semantics(
      key: _sexSection,
      header: true,
      child: Text('Cinsiyetin', style: OnboardingTheme.heading(23)),
    ),
    const SizedBox(height: 6),
    const Text(
      'Günlük enerji ihtiyacını hesaplamak için soruyoruz.',
      style: OnboardingTheme.hint,
    ),
    const SizedBox(height: 14),
    Row(
      children: [
        Expanded(child: _sexChoice(IntroSex.female)),
        const SizedBox(width: 8),
        Expanded(child: _sexChoice(IntroSex.male)),
      ],
    ),
    const SizedBox(height: 8),
    _sexChoice(IntroSex.unspecified),
    if (_sexMissing)
      Padding(
        padding: const EdgeInsets.only(top: 8),
        child: Semantics(
          liveRegion: true,
          child: const Text(
            'Bir seçenek belirle.',
            style: TextStyle(
              color: OnboardingTheme.error,
              fontSize: 13,
              height: 1.4,
            ),
          ),
        ),
      ),
    const SizedBox(height: 24),
    Semantics(
      header: true,
      child: Text('Günün nasıl geçiyor?', style: OnboardingTheme.heading(23)),
    ),
    const SizedBox(height: 14),
    Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        for (final (index, activity) in IntroActivity.values.indexed) ...[
          if (index > 0) const SizedBox(width: 8),
          Expanded(
            child: OnboardingChoiceCard(
              key: ValueKey('onboarding-activity-${activity.name}'),
              label: activity.label,
              icon: activity.icon,
              selected: _activity == activity,
              compact: true,
              onTap: () => setState(() => _activity = activity),
            ),
          ),
        ],
      ],
    ),
    const SizedBox(height: 20),
    const OnboardingHint(
      'Yaş, boy ve cinsiyet yalnız önerini hesaplamak için kullanılır; '
      'hesabına kaydedilmez.',
    ),
    const SizedBox(height: 24),
    const Spacer(),
    FilledButton(
      key: const ValueKey('onboarding-review'),
      onPressed: _review,
      child: const Text('Devam et'),
    ),
    const SizedBox(height: 12),
  ];

  Widget _sexChoice(IntroSex sex) => OnboardingChoiceCard(
    key: ValueKey('onboarding-sex-${sex.name}'),
    label: sex.label,
    selected: _sex == sex,
    compact: true,
    onTap: () => setState(() {
      _sex = sex;
      _sexMissing = false;
    }),
  );

  List<Widget> _summary() => [
    Container(
      decoration: BoxDecoration(
        color: OnboardingTheme.soft,
        borderRadius: BorderRadius.circular(28),
      ),
      padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 10),
      child: Row(
        children: [
          Expanded(
            child: Semantics(
              header: true,
              child: Text(
                'Güzel bir\nbaşlangıç!',
                style: OnboardingTheme.heading(29),
              ),
            ),
          ),
          Image.asset(
            'assets/limely/maskotlar/limely-maskot-kutlama.png',
            width: 128,
            height: 128,
            cacheWidth: 512,
            filterQuality: FilterQuality.high,
            excludeFromSemantics: true,
          ),
        ],
      ),
    ),
    const SizedBox(height: 20),
    StarterSuggestionCard(_suggestion),
    const SizedBox(height: 16),
    Container(
      padding: const EdgeInsets.symmetric(horizontal: 18),
      decoration: BoxDecoration(
        color: Colors.white,
        border: Border.all(color: const Color(0xFFDFE7DA)),
        borderRadius: BorderRadius.circular(24),
        boxShadow: OnboardingTheme.shadow,
      ),
      child: Column(
        children: [
          for (final (index, row) in [
            ('sprout', 'Hedefin', _goal.label),
            ('user-round', 'Cinsiyetin', _sex!.label),
            ('calendar-days', 'Yaşın', '${int.parse(_age.text.trim())} yaş'),
            ('height', 'Boyun', '${int.parse(_height.text.trim())} cm'),
            (
              'body-scale',
              'Kilon',
              '${_weight.text.trim().replaceAll('.', ',')} kg',
            ),
            ('walk', 'Günlük ritmin', _activity.label),
          ].indexed) ...[
            if (index > 0) const Divider(height: 1, color: Color(0xFFE9EDE4)),
            ConstrainedBox(
              constraints: const BoxConstraints(minHeight: 56),
              child: Padding(
                padding: const EdgeInsets.symmetric(vertical: 10),
                child: Row(
                  children: [
                    OnboardingIcon(row.$1, size: 22),
                    const SizedBox(width: 14),
                    Expanded(child: Text(row.$2, style: OnboardingTheme.hint)),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Text(
                        row.$3,
                        textAlign: TextAlign.right,
                        style: const TextStyle(
                          fontSize: 15,
                          height: 1.2,
                          fontWeight: FontWeight.w600,
                          color: OnboardingTheme.ink,
                        ),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ],
        ],
      ),
    ),
    const SizedBox(height: 16),
    const OnboardingHint(
      'Kilon, ilk girişinde hesabına ilk ölçümün olarak kaydedilir.',
    ),
    const SizedBox(height: 24),
    const Spacer(),
    FilledButton(
      key: const ValueKey('onboarding-account'),
      onPressed: () => _createAccount(acceptSuggestion: true),
      child: const Text('Hedefi onayla'),
    ),
    const SizedBox(height: 8),
    TextButton(
      key: const ValueKey('onboarding-skip-suggestion'),
      onPressed: () => _createAccount(acceptSuggestion: false),
      child: const Text('Hedef belirlemeden devam et'),
    ),
  ];
}
