import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:smart_nutrition_mobile/core/network/json_api.dart';
import 'package:smart_nutrition_mobile/core/theme/app_theme.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/client_tasks/client_task_detail_page.dart';
import 'package:smart_nutrition_mobile/features/navigation/main_shell.dart';
import 'package:smart_nutrition_mobile/features/notifications/notification_center.dart';
import 'package:smart_nutrition_mobile/features/notifications/notification_feed.dart';
import 'package:smart_nutrition_mobile/features/notifications/notifications_page.dart';
import 'package:smart_nutrition_mobile/features/nutrition/meal_log_detail_page.dart';

import 'day_test_support.dart';
import 'water_test_support.dart';

const _taskId = '11111111-1111-4111-8111-111111111111';
const _commentId = '22222222-2222-4222-8222-222222222222';
const _ownCommentId = '33333333-3333-4333-8333-333333333333';

/// Adds the dietitian's task and comment to the synthetic day.
class _Session extends DayTestSession {
  final clock = DateTime.now().toUtc();
  bool hasTask = true, reminder = false;
  String taskStatus = 'pending';
  DateTime? dueAt;
  final failing = <String>{};
  int commentTotal = 2;

  void renew() {
    authenticated = true;
    notifyListeners();
  }

  JsonApiResponse _reply(Object? body) =>
      (statusCode: 200, body: body, hasBody: true, retryAfter: null);

  @override
  Future<JsonApiResponse> authorizedRequest({
    required String path,
    Map<String, Object?>? payload,
    String? profileContext,
    String? method,
    int maxResponseBytes = 65536,
  }) async {
    final uri = Uri.parse(path);
    if (failing.any(uri.path.contains)) {
      return (statusCode: 500, body: null, hasBody: false, retryAfter: null);
    }
    if (uri.path == '/api/v1/client-tasks') {
      requests.add(path);
      return _reply(<String, dynamic>{
        'totalCount': hasTask ? 1 : 0,
        'items': [
          if (hasTask)
            <String, dynamic>{
              'id': _taskId,
              'clientId': owner,
              'dietitianId': waterClientId,
              'relationshipId': waterId,
              'description': 'Haftada iki gün balık ye',
              'status': taskStatus,
              'dueAt': dueAt?.toIso8601String(),
              'isReminderEnabled': reminder,
              'createdAt': clock
                  .subtract(const Duration(days: 3))
                  .toIso8601String(),
              'updatedAt': clock
                  .subtract(const Duration(days: 3))
                  .toIso8601String(),
              'versionNumber': 1,
            },
        ],
      });
    }
    if (uri.path.endsWith('/comments')) {
      requests.add(path);
      Map<String, dynamic> comment(String id, String author, String text) => {
        'id': id,
        'mealLogId': waterId,
        'authorUserId': author,
        'text': text,
        'createdAt': clock.subtract(const Duration(hours: 1)).toIso8601String(),
        'parentCommentId': null,
      };
      return _reply(<String, dynamic>{
        'totalCount': commentTotal,
        'items': [
          comment(_commentId, waterClientId, 'Eline sağlık, dengeli olmuş'),
          comment(_ownCommentId, owner, 'Kendi yazdığım not'),
        ],
      });
    }
    final response = await super.authorizedRequest(
      path: path,
      payload: payload,
      profileContext: profileContext,
      method: method,
      maxResponseBytes: maxResponseBytes,
    );
    if (uri.path == '/api/v1/nutrition-plans/active' && hasPlan) {
      (response.body! as Map<String, dynamic>)['createdAt'] = clock
          .subtract(const Duration(days: 2))
          .toIso8601String();
    }
    return response;
  }
}

String _date(DateTime day) =>
    '${day.year}-${day.month.toString().padLeft(2, '0')}-${day.day.toString().padLeft(2, '0')}';

void main() {
  late _Session session;
  setUp(() => session = _Session());
  tearDown(() => session.dispose());

  Future<NotificationResult> load() =>
      NotificationFeed(session).load(now: DateTime.now());

  test('real tasks, comments and programs are listed newest first', () async {
    final result = await load();
    expect(result.items.map((item) => item.title), [
      'Kahvaltı kaydına yorum geldi',
      'Yeni programın hazır',
      'Yeni görevin var',
    ]);
    expect(result.unread, 3);
    expect(result.missingSources, 0);
    // The user's own words are not news.
    expect(result.items.map((item) => item.body), isNot(contains('Kendi')));
  });

  test('seen items stay read and are kept per account', () async {
    final feed = NotificationFeed(session);
    await feed.markSeen(await load());
    expect((await load()).unread, 0);
    session.dueAt = session.clock.add(const Duration(hours: 5));
    session.reminder = true;
    final reminded = await load();
    expect(reminded.unread, 1);
    expect(
      reminded.items.firstWhere((item) => item.unread).title,
      'Görevinin süresi dolmak üzere',
    );
    session.changeOwner();
    expect((await load()).unread, greaterThan(1));
  });

  test('closed tasks and switched off reminders are not announced', () async {
    session.dueAt = session.clock.add(const Duration(hours: 5));
    expect((await load()).items.last.title, 'Yeni görevin var');
    session.taskStatus = 'completed';
    expect(
      (await load()).items.where((item) => item.kind == NotificationKind.task),
      isEmpty,
    );
  });

  test('an expired program is announced once with its end date', () async {
    final end = DateTime.now().subtract(const Duration(days: 4));
    session.planEnd = _date(end);
    final plan = (await load()).items.singleWhere(
      (item) => item.kind == NotificationKind.plan,
    );
    expect(plan.title, startsWith('Programın ${end.day} '));
    expect(plan.title, endsWith('sona erdi.'));
  });

  test('a personal plan is not news from a dietitian', () async {
    session.assigned = false;
    expect(
      (await load()).items.where((item) => item.kind == NotificationKind.plan),
      isEmpty,
    );
  });

  test('a failed source is reported without hiding the others', () async {
    session.failing.add('client-tasks');
    final partial = await load();
    expect(partial.missingSources, 1);
    expect(partial.items, hasLength(2));
    session.failing.addAll(['meal-logs', 'nutrition-plans']);
    expect((await load()).failed, isTrue);
  });

  test('long comment threads are read from their last page', () async {
    session.commentTotal = 22;
    await load();
    final requests = session.requests.where((path) => path.contains('page='));
    expect(requests.where((path) => path.contains('/comments?page=3&')), [
      isNotNull,
    ]);
    expect(requests.where((path) => path.contains('/comments?page=2&')), [
      isNotNull,
    ]);
  });

  test('time labels follow the calendar day', () {
    final now = DateTime(2026, 12, 22, 9);
    expect(notificationTime(DateTime(2026, 12, 22, 8, 5), now), 'Bugün 08:05');
    expect(notificationTime(DateTime(2026, 12, 21, 23), now), 'Dün');
    expect(notificationTime(DateTime(2026, 12, 4), now), '4 Aralık');
  });

  Future<void> pumpShell(WidgetTester tester) async {
    addTearDown(() async => tester.pumpWidget(const SizedBox.shrink()));
    await tester.pumpWidget(
      AuthSessionScope(
        session: session,
        child: MaterialApp(theme: AppTheme.light, home: const MainShell()),
      ),
    );
    await tester.pumpAndSettle();
  }

  Finder bell(String tooltip) => find.byTooltip(tooltip);

  testWidgets('the bell counts, opens and clears on every tab', (tester) async {
    await pumpShell(tester);
    expect(bell('Bildirimler, 3 yeni'), findsOneWidget);
    await tester.tap(bell('Bildirimler, 3 yeni'));
    await tester.pumpAndSettle();
    expect(find.byType(NotificationsPage), findsOneWidget);
    expect(find.text('Haftada iki gün balık ye'), findsOneWidget);
    expect(find.text('Eline sağlık, dengeli olmuş'), findsOneWidget);
    await tester.tap(find.byTooltip('Geri'));
    await tester.pumpAndSettle();
    expect(bell('Bildirimler'), findsOneWidget);
    for (final tab in ['Ölçüm', 'Planım', 'Sohbet', 'Hesabım']) {
      await tester.tap(
        find.descendant(
          of: find.byType(NavigationBar),
          matching: find.text(tab),
        ),
      );
      await tester.pumpAndSettle();
      expect(find.byType(NotificationBell).hitTestable(), findsOneWidget);
    }
    await tester.tap(find.byType(NotificationBell).hitTestable());
    await tester.pumpAndSettle();
    expect(find.byType(NotificationsPage), findsOneWidget);
  });

  testWidgets('each notification opens its own record', (tester) async {
    await pumpShell(tester);
    await tester.tap(find.byType(NotificationBell).hitTestable());
    await tester.pumpAndSettle();
    await tester.tap(find.text('Yeni görevin var'));
    await tester.pumpAndSettle();
    expect(find.byType(ClientTaskDetailPage), findsOneWidget);
    await tester.pageBack();
    await tester.pumpAndSettle();
    await tester.tap(find.text('Kahvaltı kaydına yorum geldi'));
    await tester.pumpAndSettle();
    expect(find.byType(MealLogDetailPage), findsOneWidget);
    await tester.pageBack();
    await tester.pumpAndSettle();
    await tester.tap(find.text('Yeni programın hazır'));
    await tester.pumpAndSettle();
    expect(find.byType(NotificationsPage), findsNothing);
    expect(
      tester.widget<NavigationBar>(find.byType(NavigationBar)).selectedIndex,
      2,
    );
  });

  testWidgets('empty, failed and signed out states are told apart', (
    tester,
  ) async {
    session
      ..hasTask = false
      ..hasPlan = false
      ..hasMeals = false;
    await pumpShell(tester);
    await tester.tap(bell('Bildirimler'));
    await tester.pumpAndSettle();
    expect(find.text('Şimdilik yeni bir şey yok'), findsOneWidget);
    await tester.tap(find.byTooltip('Geri'));
    await tester.pumpAndSettle();
    session.failing.addAll(['client-tasks', 'meal-logs', 'nutrition-plans']);
    await tester.tap(bell('Bildirimler'));
    await tester.pumpAndSettle();
    expect(find.text('Bildirimler yüklenemedi'), findsOneWidget);
    session.failing.clear();
    session.hasTask = true;
    await tester.tap(find.text('Tekrar dene'));
    await tester.pumpAndSettle();
    expect(find.text('Yeni görevin var'), findsOneWidget);
    session.end();
    await tester.pumpAndSettle();
    expect(find.text('Yeni görevin var'), findsNothing);
  });

  testWidgets('content is hidden while the app is in the background', (
    tester,
  ) async {
    await pumpShell(tester);
    await tester.tap(find.byType(NotificationBell).hitTestable());
    await tester.pumpAndSettle();
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    await tester.pump();
    expect(find.text('Eline sağlık, dengeli olmuş'), findsNothing);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await tester.pumpAndSettle();
    expect(find.text('Eline sağlık, dengeli olmuş'), findsOneWidget);
  });

  testWidgets('an open list still works after the session was renewed', (
    tester,
  ) async {
    await pumpShell(tester);
    await tester.tap(find.byType(NotificationBell).hitTestable());
    await tester.pumpAndSettle();
    session.end();
    await tester.pumpAndSettle();
    expect(find.text('Yeni programın hazır'), findsNothing);
    session.renew();
    await tester.pumpAndSettle();
    await tester.tap(find.text('Yeni programın hazır'));
    await tester.pumpAndSettle();
    expect(
      tester.widget<NavigationBar>(find.byType(NavigationBar)).selectedIndex,
      2,
    );
    expect(bell('Bildirimler').hitTestable(), findsOneWidget);
  });

  testWidgets('an account change drops the previous count', (tester) async {
    await pumpShell(tester);
    expect(bell('Bildirimler, 3 yeni'), findsOneWidget);
    session
      ..hasTask = false
      ..hasPlan = false
      ..hasMeals = false;
    session.changeOwner();
    await tester.pumpAndSettle();
    expect(bell('Bildirimler'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  for (final (width, scale) in [(320.0, 2.0), (390.0, 1.0)]) {
    testWidgets('list fits $width px at text scale $scale', (tester) async {
      tester.view.devicePixelRatio = 1;
      tester.view.physicalSize = Size(width, 844);
      tester.platformDispatcher.textScaleFactorTestValue = scale;
      addTearDown(tester.view.resetDevicePixelRatio);
      addTearDown(tester.view.resetPhysicalSize);
      addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
      await pumpShell(tester);
      await tester.tap(find.byType(NotificationBell).hitTestable());
      await tester.pumpAndSettle();
      expect(find.text('Kahvaltı kaydına yorum geldi'), findsOneWidget);
      expect(tester.takeException(), isNull);
    });
  }
}
