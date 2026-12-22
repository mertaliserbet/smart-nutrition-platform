import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import 'limely_mascot.dart';
import 'onboarding_controls.dart';
import 'onboarding_theme.dart';

/// Three optional pages; the start and login actions stay put on all of them.
class WelcomeView extends StatefulWidget {
  const WelcomeView({
    required this.onStart,
    required this.onLogin,
    required this.onDietitian,
    super.key,
  });
  final VoidCallback onStart;
  final VoidCallback onLogin;
  final VoidCallback onDietitian;

  @override
  State<WelcomeView> createState() => _WelcomeViewState();
}

class _WelcomeViewState extends State<WelcomeView> {
  static const _pageCount = 3;
  final _pages = PageController();
  int _page = 0;

  @override
  void dispose() {
    _pages.dispose();
    super.dispose();
  }

  void _show(int page) {
    if (MediaQuery.disableAnimationsOf(context)) {
      _pages.jumpToPage(page);
    } else {
      _pages.animateToPage(
        page,
        duration: const Duration(milliseconds: 280),
        curve: Curves.easeOutCubic,
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    // The last page runs its photo underneath the status bar.
    final overPhoto = _page == _pageCount - 1;
    return AnnotatedRegion<SystemUiOverlayStyle>(
      value: SystemUiOverlayStyle(
        statusBarColor: Colors.transparent,
        statusBarBrightness: overPhoto ? Brightness.dark : Brightness.light,
        statusBarIconBrightness: overPhoto ? Brightness.light : Brightness.dark,
        systemNavigationBarColor: OnboardingTheme.background,
        systemNavigationBarIconBrightness: Brightness.dark,
      ),
      child: Scaffold(
        body: LayoutBuilder(
          builder: (context, constraints) {
            // Android can deliver a zero-sized viewport before its first metrics.
            if (constraints.maxWidth <= 40 || constraints.maxHeight <= 0) {
              return const SizedBox.shrink();
            }
            return Column(
              children: [
                Expanded(
                  child: PageView(
                    controller: _pages,
                    // Keeps neighbours ready, so images do not pop in.
                    allowImplicitScrolling: true,
                    onPageChanged: (page) => setState(() => _page = page),
                    children: const [
                      _GreetingPage(),
                      _FeaturesPage(),
                      _PhotoPage(),
                    ],
                  ),
                ),
                // Large text on a short screen must not push the pages out.
                ConstrainedBox(
                  constraints: BoxConstraints(
                    maxHeight: constraints.maxHeight * .7,
                  ),
                  child: SingleChildScrollView(child: _actions()),
                ),
              ],
            );
          },
        ),
      ),
    );
  }

  Widget _actions() => SafeArea(
    top: false,
    child: Padding(
      padding: const EdgeInsets.fromLTRB(20, 0, 20, 4),
      child: Center(
        heightFactor: 1,
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 440),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Row(
                mainAxisAlignment: MainAxisAlignment.center,
                children: [for (var i = 0; i < _pageCount; i++) _dot(i)],
              ),
              FilledButton(
                key: const ValueKey('onboarding-start'),
                onPressed: widget.onStart,
                child: const Text(
                  'Hadi başlayalım',
                  textAlign: TextAlign.center,
                ),
              ),
              const SizedBox(height: 8),
              SizedBox(
                width: double.infinity,
                child: OutlinedButton(
                  key: const ValueKey('onboarding-dietitian'),
                  onPressed: widget.onDietitian,
                  style: OutlinedButton.styleFrom(
                    foregroundColor: OnboardingTheme.ink,
                    backgroundColor: Colors.white,
                    side: const BorderSide(color: OnboardingTheme.border),
                    minimumSize: const Size(48, 52),
                    shape: RoundedRectangleBorder(
                      borderRadius: BorderRadius.circular(24),
                    ),
                    textStyle: const TextStyle(
                      fontFamily: 'Figtree',
                      fontSize: 17,
                      fontWeight: FontWeight.w700,
                    ),
                  ),
                  child: const Text(
                    'Diyetisyen misin?',
                    textAlign: TextAlign.center,
                  ),
                ),
              ),
              OnboardingLoginLink(onLogin: widget.onLogin),
            ],
          ),
        ),
      ),
    ),
  );

  Widget _dot(int index) {
    final selected = index == _page;
    return GestureDetector(
      key: ValueKey('onboarding-page-${index + 1}'),
      behavior: HitTestBehavior.opaque,
      excludeFromSemantics: true,
      onTap: () => _show(index),
      child: Semantics(
        button: true,
        selected: selected,
        label: 'Tanıtım sayfası ${index + 1} / $_pageCount',
        onTap: () => _show(index),
        child: SizedBox(
          width: 44,
          height: 44,
          child: Center(
            child: AnimatedContainer(
              duration: MediaQuery.disableAnimationsOf(context)
                  ? Duration.zero
                  : const Duration(milliseconds: 200),
              width: selected ? 24 : 8,
              height: 8,
              decoration: BoxDecoration(
                color: selected
                    ? const Color(0xFF3D7756)
                    : const Color(0xFFB3C3A5),
                borderRadius: BorderRadius.circular(8),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

/// Spreads its parts over the whole page, so tall phones show no empty band
/// above the dots. Scrolls only when the text does not fit.
class _MascotPage extends StatelessWidget {
  const _MascotPage({required this.children});
  final List<Widget> Function(double width, double height) children;

  @override
  Widget build(BuildContext context) => SafeArea(
    bottom: false,
    child: LayoutBuilder(
      builder: (context, constraints) => SingleChildScrollView(
        padding: const EdgeInsets.fromLTRB(20, 16, 20, 8),
        child: Center(
          child: ConstrainedBox(
            constraints: BoxConstraints(
              maxWidth: 440,
              minHeight: math.max(0, constraints.maxHeight - 24),
            ),
            child: Column(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                const SizedBox(height: 64, child: Center(child: _Logo(190))),
                ...children(
                  math.min(440, constraints.maxWidth - 40),
                  constraints.maxHeight,
                ),
              ],
            ),
          ),
        ),
      ),
    ),
  );
}

class _GreetingPage extends StatelessWidget {
  const _GreetingPage();

  @override
  Widget build(BuildContext context) => _MascotPage(
    children: (width, height) => [
      Center(
        child: LimelyMascot(
          key: const ValueKey('onboarding-welcome-mascot'),
          size: math.min(width * .92, (height - 290).clamp(90, 360)),
          animated: true,
          halo: true,
        ),
      ),
      Column(
        children: [
          Semantics(
            header: true,
            child: Text(
              'Merhaba, ben\nLimely!',
              textAlign: TextAlign.center,
              style: OnboardingTheme.heading(40),
            ),
          ),
          const SizedBox(height: 16),
          const Text(
            'Kendine iyi gelen küçük\nadımları birlikte atalım.',
            textAlign: TextAlign.center,
            style: TextStyle(
              fontSize: 21,
              height: 1.4,
              color: OnboardingTheme.muted,
            ),
          ),
        ],
      ),
    ],
  );
}

class _FeaturesPage extends StatelessWidget {
  const _FeaturesPage();

  @override
  Widget build(BuildContext context) => _MascotPage(
    children: (width, height) {
      // Cards grow with the page; the mascot takes what they leave.
      final padding = (7 + (height - 452) * .045).clamp(7.0, 18.0);
      final cards = 3 * (44 + 2 * padding) + 16;
      final spare = height - cards;
      final mascot = math.min(
        width * .68,
        spare < 260
            ? math.min(80.0, spare - 142)
            : math.min(260.0, spare - 180),
      );
      return [
        // Too small to recognise below this; the cards matter more.
        if (mascot >= 60)
          Center(
            child: LimelyMascot(size: mascot, pose: 'su-molasi', halo: true),
          ),
        Semantics(
          header: true,
          child: Text(
            'Birlikte neler yapabiliriz?',
            textAlign: TextAlign.center,
            style: OnboardingTheme.heading(29),
          ),
        ),
        Column(
          spacing: 8,
          children: [
            OnboardingInfoCard(
              leading: const _FeatureIcon('beyaz/camera'),
              title: 'Öğününü fotoğrafla ekle',
              text: 'Yemekleri ben tanırım, miktarı sen girersin.',
              padding: padding,
            ),
            OnboardingInfoCard(
              leading: const _FeatureIcon('koyu/glass-water'),
              title: 'Gününü tek yerde gör',
              text: 'Öğünlerin, suyun ve ölçümlerin bir arada.',
              padding: padding,
            ),
            OnboardingInfoCard(
              leading: const _FeatureIcon('koyu/user-round'),
              title: 'İstersen diyetisyenle ilerle',
              text: 'Tek başına da kullanabilirsin.',
              padding: padding,
            ),
          ],
        ),
      ];
    },
  );
}

class _FeatureIcon extends StatelessWidget {
  const _FeatureIcon(this.name);
  final String name;

  @override
  Widget build(BuildContext context) => Image.asset(
    'assets/limely/ikonlar/$name.png',
    width: 24,
    height: 24,
    // The camera only ships in white.
    color: OnboardingTheme.ink,
    excludeFromSemantics: true,
    filterQuality: FilterQuality.high,
  );
}

class _PhotoPage extends StatelessWidget {
  const _PhotoPage();

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, constraints) {
      // The photo fills whatever the text below leaves. Short screens drop the
      // logo, already seen on the other pages, to keep the photo readable.
      final short = constraints.maxHeight < 480;
      final photo = math.max(
        120.0,
        math.min(
          constraints.maxHeight * .66,
          constraints.maxHeight - (short ? 237 : 285),
        ),
      );
      final mascot = (constraints.maxHeight * .21).clamp(104.0, 150.0);
      return SingleChildScrollView(
        child: Column(
          children: [
            SizedBox(
              height: photo + mascot * .42,
              child: Stack(
                children: [
                  Positioned(
                    left: 0,
                    top: 0,
                    right: 0,
                    height: photo,
                    child: const _MealPhoto(),
                  ),
                  Positioned(
                    left: 4,
                    right: 20,
                    bottom: 0,
                    child: Row(
                      children: [
                        LimelyMascot(size: mascot),
                        const Flexible(child: _Bubble('Afiyet olsun!')),
                      ],
                    ),
                  ),
                ],
              ),
            ),
            SafeArea(
              top: false,
              bottom: false,
              child: Padding(
                padding: const EdgeInsets.fromLTRB(20, 8, 20, 8),
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 440),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      if (!short) ...[
                        const _Logo(116),
                        const SizedBox(height: 12),
                      ],
                      Semantics(
                        header: true,
                        child: Text(
                          'Tabağını çek,\nöğününü kaydet.',
                          style: OnboardingTheme.heading(30),
                        ),
                      ),
                      const SizedBox(height: 10),
                      const Text(
                        'Öğünlerin, suyun ve ölçümlerin tek yerde. '
                        'İstersen bir diyetisyenle birlikte.',
                        style: OnboardingTheme.body,
                      ),
                    ],
                  ),
                ),
              ),
            ),
          ],
        ),
      );
    },
  );
}

class _MealPhoto extends StatelessWidget {
  const _MealPhoto();

  @override
  Widget build(BuildContext context) => Semantics(
    image: true,
    label: 'Bulgur, ızgara tavuk ve salata tabağı',
    child: ExcludeSemantics(
      child: ClipRRect(
        borderRadius: const BorderRadius.vertical(bottom: Radius.circular(36)),
        // Labels point at the food, so they keep their size on the photo.
        child: MediaQuery.withNoTextScaling(
          child: Stack(
            fit: StackFit.expand,
            children: [
              Image.asset(
                'assets/limely/gorseller/limely-ogun-tabagi.png',
                fit: BoxFit.cover,
                alignment: const Alignment(.28, 0),
                filterQuality: FilterQuality.high,
              ),
              const Align(
                alignment: Alignment.topCenter,
                child: SizedBox(
                  height: 90,
                  width: double.infinity,
                  child: DecoratedBox(
                    decoration: BoxDecoration(
                      gradient: LinearGradient(
                        begin: Alignment.topCenter,
                        end: Alignment.bottomCenter,
                        colors: [Color(0xCC14241C), Color(0x0014241C)],
                      ),
                    ),
                  ),
                ),
              ),
              const Align(
                alignment: Alignment(-.74, -.26),
                child: _FoodTag('Bulgur'),
              ),
              const Align(
                alignment: Alignment(.83, -.36),
                child: _FoodTag('Salata'),
              ),
              const Align(
                alignment: Alignment(.52, .24),
                child: _FoodTag('Izgara tavuk'),
              ),
            ],
          ),
        ),
      ),
    ),
  );
}

class _FoodTag extends StatelessWidget {
  const _FoodTag(this.label);
  final String label;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: BoxDecoration(
      color: Colors.white,
      borderRadius: BorderRadius.circular(12),
      boxShadow: OnboardingTheme.shadow,
    ),
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 11, vertical: 6),
      child: Text(
        label,
        style: const TextStyle(
          fontSize: 14,
          fontWeight: FontWeight.w700,
          color: OnboardingTheme.ink,
        ),
      ),
    ),
  );
}

class _Bubble extends StatelessWidget {
  const _Bubble(this.text);
  final String text;

  @override
  Widget build(BuildContext context) => DecoratedBox(
    decoration: const BoxDecoration(
      color: Colors.white,
      borderRadius: BorderRadius.only(
        topLeft: Radius.circular(18),
        topRight: Radius.circular(18),
        bottomRight: Radius.circular(18),
        bottomLeft: Radius.circular(4),
      ),
      boxShadow: OnboardingTheme.shadow,
    ),
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 9),
      child: Text(
        text,
        style: const TextStyle(
          fontSize: 16,
          fontWeight: FontWeight.w700,
          color: OnboardingTheme.ink,
        ),
      ),
    ),
  );
}

class _Logo extends StatelessWidget {
  const _Logo(this.width);
  final double width;

  @override
  Widget build(BuildContext context) => Semantics(
    label: 'Limely',
    image: true,
    child: Image.asset(
      'assets/limely/logolar/limely-yazili-logo-renkli.png',
      width: width,
      cacheWidth: 600,
      filterQuality: FilterQuality.high,
      excludeFromSemantics: true,
    ),
  );
}
