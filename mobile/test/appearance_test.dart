import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/appearance/appearance_controller.dart';
import 'package:smart_nutrition_mobile/features/appearance/limely_palette.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/navigation/main_shell.dart';

import 'day_test_support.dart';

const _other = '99999999-9999-4999-8999-999999999999';

class _Session extends DayTestSession {
  void enter(String id) {
    owner = id;
    authenticated = true;
    notifyListeners();
  }

  void lose() {
    authenticated = false;
    notifyListeners();
  }
}

class _SlowStore extends AppearanceStore {
  final reading = Completer<LimelyPalette>();
  @override
  Future<LimelyPalette> read(String owner) => reading.future;
}

class _FullStore extends AppearanceStore {
  @override
  Future<void> write(String owner, LimelyPalette palette) async =>
      throw StateError('full');
}

void main() {
  late _Session session;
  setUp(() {
    FlutterSecureStorage.setMockInitialValues({});
    session = _Session();
  });
  tearDown(() => session.dispose());

  test('everyone starts with the classic colors and keeps a choice', () async {
    final first = AppearanceController(session);
    await pumpEventQueue();
    expect(first.palette, LimelyPalette.classic);
    expect(await first.choose(LimelyPalette.balanced), isTrue);
    expect(await first.choose(LimelyPalette.purple), isTrue);
    first.dispose();
    final reopened = AppearanceController(session);
    await pumpEventQueue();
    expect(reopened.palette, LimelyPalette.purple);
    reopened.dispose();
  });

  test('colors belong to the account and survive a token renewal', () async {
    final mine = session.user!.id;
    final controller = AppearanceController(session);
    await controller.choose(LimelyPalette.balanced);
    session.lose();
    expect(controller.palette, LimelyPalette.balanced);
    session.enter(mine);
    expect(controller.palette, LimelyPalette.balanced);
    session.enter(_other);
    expect(controller.palette, LimelyPalette.classic);
    await pumpEventQueue();
    expect(controller.palette, LimelyPalette.classic);
    session.enter(mine);
    await pumpEventQueue();
    expect(controller.palette, LimelyPalette.balanced);
    controller.dispose();
  });

  test('a slow read never replaces a newer choice', () async {
    final store = _SlowStore();
    final controller = AppearanceController(session, store: store);
    await controller.choose(LimelyPalette.purple);
    store.reading.complete(LimelyPalette.balanced);
    await pumpEventQueue();
    expect(controller.palette, LimelyPalette.purple);
    controller.dispose();
  });

  Future<AppearanceController> pumpShell(
    WidgetTester tester, {
    AppearanceStore store = const AppearanceStore(),
    double scale = 1,
  }) async {
    tester.view.devicePixelRatio = 1;
    tester.view.physicalSize = const Size(390, 920);
    addTearDown(tester.view.reset);
    final controller = AppearanceController(session, store: store);
    addTearDown(controller.dispose);
    addTearDown(() async => tester.pumpWidget(const SizedBox.shrink()));
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: AppearanceScope(
          controller: controller,
          child: MaterialApp(
            theme: AppTheme.light,
            builder: (context, child) => MediaQuery(
              data: MediaQuery.of(context).copyWith(
                disableAnimations: true,
                textScaler: TextScaler.linear(scale),
              ),
              child: child!,
            ),
            home: const MainShell(),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
    return controller;
  }

  Future<void> openPicker(WidgetTester tester) async {
    await tester.tap(find.text('Hesabım'));
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.text('Görünüm'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Görünüm'));
    await tester.pumpAndSettle();
  }

  Finder bottle(String name) => find.byWidgetPredicate(
    (widget) =>
        widget is Image &&
        widget.image is AssetImage &&
        (widget.image as AssetImage).assetName.endsWith('su-sisesi-$name.png'),
  );

  testWidgets('a choice in Hesabım recolors Günüm at once', (tester) async {
    await pumpShell(tester);
    expect(bottle('az'), findsOneWidget);
    await openPicker(tester);
    expect(find.text('Klasik (varsayılan)'), findsOneWidget);
    await tester.tap(find.text('Dengeli'));
    await tester.pumpAndSettle();
    expect(
      tester.getSemantics(find.byKey(const ValueKey('palette-balanced'))),
      isSemantics(isChecked: true, isInMutuallyExclusiveGroup: true),
    );
    await tester.tap(find.byTooltip('Görünüm seçimini kapat'));
    await tester.pumpAndSettle();
    expect(find.text('Renklerin: Dengeli'), findsOneWidget);
    await tester.tap(find.text('Günüm'));
    await tester.pumpAndSettle();
    expect(bottle('az-mavi'), findsOneWidget);
    expect(bottle('az'), findsNothing);
  });

  testWidgets('a choice that cannot be kept is said so', (tester) async {
    final controller = await pumpShell(tester, store: _FullStore());
    await openPicker(tester);
    await tester.tap(find.text('Morlu'));
    await tester.pumpAndSettle();
    expect(controller.palette, LimelyPalette.purple);
    expect(find.textContaining('Seçimin kaydedilemedi'), findsOneWidget);
  });

  testWidgets('every palette fits all tabs with large text', (tester) async {
    final controller = await pumpShell(tester, scale: 1.6);
    for (final palette in LimelyPalette.values) {
      await controller.choose(palette);
      for (final tab in ['Ölçüm', 'Planım', 'Sohbet', 'Hesabım', 'Günüm']) {
        await tester.tap(
          find.descendant(
            of: find.byType(NavigationBar),
            matching: find.text(tab),
          ),
        );
        await tester.pumpAndSettle();
        expect(tester.takeException(), isNull);
      }
    }
    await openPicker(tester);
    expect(tester.takeException(), isNull);
  });
}
