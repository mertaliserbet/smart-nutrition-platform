import 'dart:async';
import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../../core/network/api_config.dart';
import '../auth/auth_session.dart';
import 'limely_palette.dart';

/// Keeps one palette name per account on this device.
class AppearanceStore {
  const AppearanceStore();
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
  static String _key(String owner) =>
      'smart_nutrition.appearance.v1.${base64UrlEncode(utf8.encode('${ApiConfig.baseUri.origin}|$owner'))}';

  Future<LimelyPalette> read(String owner) async {
    try {
      final name = await _storage.read(key: _key(owner));
      return LimelyPalette.values.asNameMap()[name] ?? LimelyPalette.classic;
    } catch (_) {
      return LimelyPalette.classic;
    }
  }

  Future<void> write(String owner, LimelyPalette palette) =>
      _storage.write(key: _key(owner), value: palette.name);
}

/// The signed-in person's colors. Everyone else sees the classic ones.
class AppearanceController extends ChangeNotifier {
  AppearanceController(this.session, {this.store = const AppearanceStore()}) {
    session.addListener(_followAccount);
    _followAccount();
  }
  final AuthSession session;
  final AppearanceStore store;

  LimelyPalette _palette = LimelyPalette.classic;
  LimelyPalette get palette => _palette;
  String? _owner;
  int _revision = 0;
  bool _disposed = false;
  Future<void> _writes = Future.value();

  void _followAccount() {
    final owner = session.user?.id;
    // Access is briefly missing while a token is renewed; keep the colors then.
    if (owner == null || owner == _owner) return;
    _owner = owner;
    _show(LimelyPalette.classic);
    unawaited(_load(owner));
  }

  Future<void> _load(String owner) async {
    final revision = ++_revision;
    final saved = await store.read(owner);
    // A choice made meanwhile, or another account, wins over this read.
    if (!_disposed && revision == _revision) _show(saved);
  }

  /// Applies at once. False means the choice could not be kept for next time.
  Future<bool> choose(LimelyPalette palette) async {
    final owner = session.user?.id;
    if (owner == null || owner != _owner) return false;
    ++_revision;
    _show(palette);
    // One after another, so the last choice is also the one that stays.
    final write = _writes.then((_) => store.write(owner, palette));
    _writes = write.catchError((_) {});
    try {
      await write;
      return true;
    } catch (_) {
      return false;
    }
  }

  void _show(LimelyPalette palette) {
    if (palette == _palette) return;
    _palette = palette;
    notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    session.removeListener(_followAccount);
    super.dispose();
  }
}

class AppearanceScope extends InheritedNotifier<AppearanceController> {
  const AppearanceScope({
    required AppearanceController controller,
    required super.child,
    super.key,
  }) : super(notifier: controller);

  static AppearanceController? maybeOf(BuildContext context) =>
      context.dependOnInheritedWidgetOfExactType<AppearanceScope>()?.notifier;
}
