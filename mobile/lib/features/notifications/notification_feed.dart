import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../../core/network/api_config.dart';
import '../auth/auth_session.dart';
import '../client_tasks/client_task_api.dart';
import '../home/day_plan_cards.dart';
import '../nutrition/meal_log_api.dart';
import '../nutrition/meal_log_comment_api.dart';
import '../nutrition/nutrition_plan_api.dart';

enum NotificationKind { task, comment, plan }

class NotificationItem {
  const NotificationItem({
    required this.id,
    required this.kind,
    required this.targetId,
    required this.title,
    required this.body,
    required this.at,
    this.unread = true,
  });
  final String id, targetId, title, body;
  final NotificationKind kind;
  final DateTime at;
  final bool unread;
}

class NotificationResult {
  const NotificationResult(this.items, {this.missingSources = 0});
  final List<NotificationItem> items;

  /// How many of tasks, comments and program could not be read.
  final int missingSources;
  bool get failed => missingSources == NotificationFeed.sourceCount;
  int get unread => items.where((item) => item.unread).length;
}

/// Only record ids are kept, so no note or health value reaches the device.
class NotificationSeenStore {
  const NotificationSeenStore();
  static const _storage = FlutterSecureStorage(
    aOptions: AndroidOptions(
      resetOnError: false,
      migrateOnAlgorithmChange: false,
    ),
    iOptions: IOSOptions(
      accessibility: KeychainAccessibility.unlocked_this_device,
      synchronizable: false,
    ),
  );
  static const _limit = 200;
  static String _key(String owner) =>
      'smart_nutrition.notifications.v1.${base64UrlEncode(utf8.encode('${ApiConfig.baseUri.origin}|$owner'))}';

  Future<List<String>> read(String owner) async {
    try {
      final value = await _storage.read(key: _key(owner));
      return value == null
          ? []
          : (jsonDecode(value) as List<dynamic>).cast<String>().toList();
    } catch (_) {
      // At worst something already read is shown as new again.
      return [];
    }
  }

  Future<void> add(String owner, Iterable<String> ids) async {
    final all = {...ids, ...await read(owner)}.take(_limit).toList();
    try {
      await _storage.write(key: _key(owner), value: jsonEncode(all));
    } catch (_) {
      // Same consequence as a failed read.
    }
  }
}

/// Builds the list from records the client can already read. There is no
/// notification endpoint, so nothing arrives while the app is closed.
class NotificationFeed {
  NotificationFeed(
    this.session, {
    this.seen = const NotificationSeenStore(),
    ClientTaskApi? tasks,
    MealLogApi? meals,
    MealLogCommentApi? comments,
    NutritionPlanApi? plans,
  }) : tasks = tasks ?? ClientTaskApi(session),
       meals = meals ?? MealLogApi(session),
       _comments = comments ?? MealLogCommentApi(session),
       _plans = plans ?? NutritionPlanApi(session);

  final AuthSession session;
  final NotificationSeenStore seen;
  final ClientTaskApi tasks;
  final MealLogApi meals;
  final MealLogCommentApi _comments;
  final NutritionPlanApi _plans;

  static const sourceCount = 3;
  static const _keep = Duration(days: 30);
  static const _commentedMealAge = Duration(days: 7);
  static const _commentedMealLimit = 10;
  static const _taskPageLimit = 5;

  Future<NotificationResult> load({required DateTime now}) async {
    final owner = session.user?.id;
    if (owner == null) {
      return const NotificationResult([], missingSources: sourceCount);
    }
    final sources = await Future.wait([
      _orNull(_taskItems(now)),
      _orNull(_commentItems(owner, now)),
      _orNull(_planItems(now)),
    ]);
    final read = (await seen.read(owner)).toSet();
    if (session.user?.id != owner) {
      return const NotificationResult([], missingSources: sourceCount);
    }
    final items = [
      for (final item in sources.nonNulls.expand((items) => items))
        if (now.difference(item.at) < _keep)
          NotificationItem(
            id: item.id,
            kind: item.kind,
            targetId: item.targetId,
            title: item.title,
            body: item.body,
            at: item.at,
            unread: !read.contains(item.id),
          ),
    ]..sort((a, b) => b.at.compareTo(a.at));
    return NotificationResult(
      items,
      missingSources: sources.where((source) => source == null).length,
    );
  }

  Future<void> markSeen(NotificationResult result) async {
    final owner = session.user?.id;
    if (owner == null || result.unread == 0) return;
    await seen.add(owner, result.items.map((item) => item.id));
  }

  static Future<List<NotificationItem>?> _orNull(
    Future<List<NotificationItem>> source,
  ) async {
    try {
      return await source;
    } catch (_) {
      return null;
    }
  }

  Future<List<NotificationItem>> _taskItems(DateTime now) async {
    final rows = <String, ClientTask>{};
    for (var page = 1; page <= _taskPageLimit; page++) {
      final result = await tasks.list(page: page);
      for (final task in result.items) {
        rows[task.id] = task;
      }
      if (page * ClientTaskApi.pageSize >= result.totalCount) break;
    }
    return [
      for (final task in rows.values.where((task) => task.isOpen))
        _taskItem(task, now),
    ];
  }

  static NotificationItem _taskItem(ClientTask task, DateTime now) {
    final due = task.isReminderEnabled ? task.dueAt : null;
    final remindAt = due?.subtract(const Duration(days: 1));
    final remind = remindAt != null && !now.isBefore(remindAt);
    return NotificationItem(
      // The reminder is news of its own, even if the task was already seen.
      id: remind
          ? 'due:${task.id}:${due!.toUtc().toIso8601String()}'
          : 'task:${task.id}',
      kind: NotificationKind.task,
      targetId: task.id,
      title: !remind
          ? 'Yeni görevin var'
          : now.isBefore(due!)
          ? 'Görevinin süresi dolmak üzere'
          : 'Görevinin süresi geçti',
      body: task.description,
      at: remind && remindAt.isAfter(task.createdAt)
          ? remindAt
          : task.createdAt,
    );
  }

  Future<List<NotificationItem>> _commentItems(
    String owner,
    DateTime now,
  ) async {
    final rows = [
      ...await meals.forRange(
        from: now.subtract(_commentedMealAge),
        to: now.add(const Duration(days: 1)),
      ),
    ]..sort((a, b) => b.consumedAt.compareTo(a.consumedAt));
    final lists = await Future.wait(
      rows.take(_commentedMealLimit).map((meal) async {
        final first = await _comments.list(meal.id);
        final last = (first.totalCount / 10).ceil();
        // Oldest first, ten a page. The last page may hold a single comment,
        // so the one before it is read as well.
        final rows = {
          for (final comment in [
            if (last <= 2) ...first.items,
            if (last > 2)
              ...(await _comments.list(meal.id, page: last - 1)).items,
            if (last > 1) ...(await _comments.list(meal.id, page: last)).items,
          ])
            comment.id: comment,
        };
        return [
          for (final comment in rows.values)
            if (comment.authorUserId != owner)
              NotificationItem(
                id: 'comment:${comment.id}',
                kind: NotificationKind.comment,
                targetId: meal.id,
                title:
                    '${nutritionMealLabels[meal.mealType] ?? 'Öğün'} kaydına yorum geldi',
                body: comment.text,
                at: comment.createdAt,
              ),
        ];
      }),
    );
    return lists.expand((items) => items).toList();
  }

  Future<List<NotificationItem>> _planItems(DateTime now) async {
    final plan = await _plans.active();
    if (plan == null || plan.dietitianId == null) return const [];
    if (plan.endedBefore(now.toLocal())) {
      final end = DateTime.parse(plan.endDate!);
      return [
        NotificationItem(
          id: 'plan-end:${plan.id}:${plan.endDate}',
          kind: NotificationKind.plan,
          targetId: plan.id,
          title: planEndedText(plan.endDate!),
          body: 'Yeni program için diyetisyeninle konuşabilirsin.',
          at: DateTime(end.year, end.month, end.day + 1),
        ),
      ];
    }
    return [
      NotificationItem(
        id: 'plan:${plan.id}',
        kind: NotificationKind.plan,
        targetId: plan.id,
        title: 'Yeni programın hazır',
        body: plan.title,
        at: plan.createdAt,
      ),
    ];
  }
}
