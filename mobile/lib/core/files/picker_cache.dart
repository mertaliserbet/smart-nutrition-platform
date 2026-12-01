import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'package:path_provider/path_provider.dart';

enum PickerCachePlatform { android, ios, other }

/// One lease across the two media features. Never sweep an entire plugin/cache
/// directory: only returned copies and identifiable artifacts of that selection.
class PickerCache {
  PickerCache({
    Future<List<Directory>> Function()? roots,
    PickerCachePlatform? platform,
  }) : _roots = roots ?? _nativeRoots,
       platform =
           platform ??
           (Platform.isAndroid
               ? PickerCachePlatform.android
               : Platform.isIOS
               ? PickerCachePlatform.ios
               : PickerCachePlatform.other);
  static final shared = PickerCache();
  static bool _active = false;
  final Future<List<Directory>> Function() _roots;
  final PickerCachePlatform platform;
  static Future<List<Directory>> _nativeRoots() async {
    if (!Platform.isAndroid && !Platform.isIOS) return [];
    return [
      await getTemporaryDirectory(),
      if (Platform.isIOS) Directory.systemTemp,
    ];
  }

  Future<PickerCacheLease?> begin({
    required bool images,
    bool recoveringLostImages = false,
  }) async {
    if (_active) return null;
    _active = true;
    PickerCacheLease? lease;
    try {
      final roots = <String>{};
      final aliases = <String, String>{};
      try {
        for (final root in await _roots()) {
          final path = await root.resolveSymbolicLinks();
          if (Directory(path).parent.path != path) {
            roots.add(path);
            aliases[File(root.absolute.path).uri.normalizePath().toFilePath()] =
                path;
          }
        }
      } catch (_) {
        /* Unknown roots never authorize deletion. */
      }
      lease = PickerCacheLease._(
        roots.toList(),
        platform,
        images,
        recoveringLostImages,
        aliases,
      );
      await lease._start();
      return lease;
    } catch (_) {
      try {
        await lease?._lock?.close();
      } catch (_) {}
      _active = false;
      rethrow;
    }
  }
}

class PickerCacheLease {
  PickerCacheLease._(
    this._roots,
    this._platform,
    this._images,
    this._recoveringLostImages,
    this._aliases,
  );
  final List<String> _roots;
  final PickerCachePlatform _platform;
  final bool _images;
  final bool _recoveringLostImages;
  final Map<String, String> _aliases;
  Set<String> _before = {};
  final Set<String> _returned = {};
  File? _marker;
  RandomAccessFile? _lock;
  bool _finished = false;
  static final _uuid = RegExp(
    r'^[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$',
  );
  static final _camera = RegExp(
    r'^[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}[0-9]+\.jpg$',
  );
  static final _markerName = RegExp(r'^[a-f0-9]{32}\.json$');
  String _name(String path) => File(path).uri.pathSegments.last;
  bool _inside(String path) =>
      _roots.any((root) => path.startsWith('$root${Platform.pathSeparator}'));
  Future<String?> _safeFile(String input) async {
    try {
      final file = File(input).absolute;
      final path = file.uri.normalizePath().toFilePath();
      if (await FileSystemEntity.type(path, followLinks: false) !=
          FileSystemEntityType.file) {
        return null;
      }
      // Reject both file links and linked ancestors, including links back into cache.
      final canonical = await File(path).resolveSymbolicLinks();
      if (!_inside(canonical)) return null;
      if (canonical == path) return canonical;
      // Android may expose /data/user/0 while resolving it to /data/data.
      // Only the OS-provided root alias can differ; links below it still fail.
      for (final alias in _aliases.entries) {
        if (path.startsWith('${alias.key}${Platform.pathSeparator}') &&
            '${alias.value}${path.substring(alias.key.length)}' == canonical) {
          return canonical;
        }
      }
      return null;
    } on FileSystemException {
      return null;
    }
  }

  bool _pluginCopy(String path) {
    final parent = File(path).parent.path, name = _name(path);
    if (_platform == PickerCachePlatform.android) {
      return _roots.contains(parent) &&
              (_camera.hasMatch(name) || name.startsWith('scaled_')) ||
          _roots.contains(Directory(parent).parent.path) &&
              _uuid.hasMatch(_name(parent));
    }
    return _platform == PickerCachePlatform.ios &&
        _roots.contains(parent) &&
        name.startsWith('image_picker_');
  }

  Future<Set<String>> _snapshot() async {
    final paths = <String>{};
    for (final root in _roots) {
      await for (final entry in Directory(root).list(followLinks: false)) {
        // Only opaque plugin identifiers enter the persistent baseline. Do not
        // inventory filenames/content belonging to other cache consumers.
        if (entry is File &&
            (_camera.hasMatch(_name(entry.path)) ||
                _platform == PickerCachePlatform.ios &&
                    _name(entry.path).startsWith('image_picker_'))) {
          paths.add(entry.path);
        }
        if (entry is Directory && _uuid.hasMatch(_name(entry.path))) {
          paths.add(entry.path);
        }
      }
    }
    return paths;
  }

  Future<void> _start() async {
    _before = await _snapshot();
    if (_roots.isEmpty) return;
    final folder = Directory(
      '${_roots.first}${Platform.pathSeparator}nutrition-picker-leases',
    );
    if (await FileSystemEntity.type(folder.path, followLinks: false) ==
        FileSystemEntityType.link) {
      return;
    }
    await folder.create();
    final id = List.generate(
      16,
      (_) => Random.secure().nextInt(256).toRadixString(16).padLeft(2, '0'),
    ).join();
    _marker = File('${folder.path}${Platform.pathSeparator}$id.json');
    _lock = await _marker!.open(mode: FileMode.write);
    await _lock!.lock();
    await _save();
  }

  Future<void> _save() async {
    final lock = _lock;
    if (lock == null) return;
    final bytes = utf8.encode(
      jsonEncode({
        'version': 1,
        'images': _images,
        'before': _before.toList(),
        'returned': _returned.toList(),
        'completed': _finished,
      }),
    );
    await lock.setPosition(0);
    await lock.truncate(0);
    await lock.writeFrom(bytes);
    await lock.flush();
  }

  Future<void> claim(String path) async {
    if (_finished) return;
    final safe = await _safeFile(path);
    if (safe != null && _pluginCopy(safe)) {
      _returned.add(safe);
      await _save();
    }
  }

  Future<void> _clean(
    Set<String> before,
    Set<String> returned,
    bool images,
  ) async {
    final candidates = {...returned};
    final scaledNames = returned
        .map(_name)
        .where((n) => n.startsWith('scaled_'))
        .map((n) => n.substring(7))
        .toSet();
    for (final path in (await _snapshot()).difference(before)) {
      final parent = File(path).parent.path, name = _name(path);
      // Camera cancellation can leave its uniquely named empty original. Gallery
      // resizing leaves the input beside the returned scaled copy. No unrelated
      // UUID directory, pre-existing file or arbitrary scaled file is swept.
      if (images &&
          _roots.contains(parent) &&
          (_platform == PickerCachePlatform.android && _camera.hasMatch(name) ||
              _platform == PickerCachePlatform.ios &&
                  name.startsWith('image_picker_'))) {
        candidates.add(path);
      }
      if (images &&
          _platform == PickerCachePlatform.android &&
          _roots.contains(parent) &&
          _uuid.hasMatch(name) &&
          await FileSystemEntity.type(path, followLinks: false) ==
              FileSystemEntityType.directory) {
        await for (final child in Directory(path).list(followLinks: false)) {
          if (child is File && scaledNames.contains(_name(child.path))) {
            candidates.add(child.path);
          }
        }
      }
    }
    for (final candidate in candidates) {
      final safe = await _safeFile(candidate);
      if (safe == null || !_pluginCopy(safe)) continue;
      await File(safe).delete();
      final parent = File(safe).parent;
      if (_roots.contains(parent.parent.path) &&
          _uuid.hasMatch(_name(parent.path)) &&
          await parent.list(followLinks: false).isEmpty) {
        await parent.delete(); // Empty directory only; never recursive.
      }
    }
  }

  Future<void> _recover() async {
    if (_roots.isEmpty) return;
    final folder = Directory(
      '${_roots.first}${Platform.pathSeparator}nutrition-picker-leases',
    );
    if (await FileSystemEntity.type(folder.path, followLinks: false) !=
        FileSystemEntityType.directory) {
      return;
    }
    await for (final entry in folder.list(followLinks: false)) {
      if (entry is! File ||
          entry.path == _marker?.path ||
          !_markerName.hasMatch(_name(entry.path)) ||
          await entry.length() > 1024 * 1024) {
        continue;
      }
      RandomAccessFile? lock;
      bool cleaned = false;
      try {
        lock = await entry.open(mode: FileMode.append);
        await lock.lock(); // Nonblocking: a live lease/process is left alone.
        final length = await lock.length();
        if (length > 1024 * 1024) continue;
        await lock.setPosition(0);
        final data = jsonDecode(utf8.decode(await lock.read(length)));
        if (data is! Map ||
            data['version'] != 1 ||
            data['images'] is! bool ||
            data['before'] is! List ||
            data['returned'] is! List) {
          continue;
        }
        // A killed process may have left an external camera still writing.
        // Without a returned copy or completed callback, keep the marker/files.
        if (data['completed'] != true &&
            (data['returned'] as List).isEmpty &&
            !(_recoveringLostImages &&
                data['images'] == true &&
                _returned.isNotEmpty)) {
          continue;
        }
        await _clean((data['before'] as List).cast<String>().toSet(), {
          ...(data['returned'] as List).cast<String>(),
          ..._returned,
        }, data['images']);
        cleaned = true;
      } catch (_) {
        /* Unknown, locked or partial markers never authorize a sweep. */
      } finally {
        await lock?.close();
      }
      if (cleaned) await entry.delete();
    }
  }

  Future<void> finish() async {
    if (_finished) return;
    _finished = true;
    bool cleaned = false;
    try {
      await _save();
      await _clean(_before, _returned, _images);
      // Recovery runs after the native lost-result callback/read, not before:
      // that callback may still need an orphaned original for normalization.
      await _recover();
      cleaned = true;
    } catch (_) {
      /* Keep the private marker for a later retry; never log filenames. */
    } finally {
      try {
        await _lock?.close();
        _lock = null;
        if (cleaned && _marker != null) await _marker!.delete();
      } catch (_) {
        /* Keep the private retry marker. */
      } finally {
        PickerCache._active = false;
      }
    }
  }
}
