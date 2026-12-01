import 'dart:io';
import 'dart:typed_data';
import 'dart:ui' as ui;
import 'package:flutter/services.dart';
import 'package:image_picker/image_picker.dart';
import '../../core/files/picker_cache.dart';

enum FoodImageSource { camera, gallery }

class FoodImageException implements Exception {
  const FoodImageException(this.message);
  final String message;
}

class FoodImage {
  FoodImage(Uint8List bytes, this.mimeType)
    : bytes = Uint8List.fromList(bytes).asUnmodifiableView();
  final Uint8List bytes;
  final String mimeType;
}

class FoodImagePicker {
  FoodImagePicker({
    ImagePicker? picker,
    PickerCache? cache,
    bool? supportsLostData,
  }) : _picker = picker ?? ImagePicker(),
       _cache = cache ?? PickerCache.shared,
       _supportsLostData = supportsLostData ?? Platform.isAndroid;
  final ImagePicker _picker;
  final PickerCache _cache;
  final bool _supportsLostData;
  Future<FoodImage?> pick(FoodImageSource source) async {
    PickerCacheLease? lease;
    try {
      lease = await _cache.begin(images: true);
      if (lease == null) {
        throw const FoodImageException(
          'Belge veya fotoğraf seçimi zaten açık.',
        );
      }
      final file = await _picker.pickImage(
        source: source == FoodImageSource.camera
            ? ImageSource.camera
            : ImageSource.gallery,
        maxWidth: 1600,
        maxHeight: 1600,
        imageQuality: 85,
        requestFullMetadata: false,
      );
      if (file == null) return null;
      await lease.claim(file.path);
      return await _read(file);
    } on PlatformException catch (e) {
      throw FoodImageException(switch (e.code) {
        'camera_access_denied' || 'camera_access_restricted' =>
          'Kamera izni verilmedi. Ayarlardan izin verebilir veya galeriden seçebilirsiniz.',
        'photo_access_denied' || 'photo_access_restricted' =>
          'Fotoğraf erişim izni verilmedi. Ayarlardan izni kontrol edin.',
        'already_active' => 'Fotoğraf seçimi zaten açık.',
        _ => 'Fotoğraf seçilemedi. Kamera veya galeriyi yeniden deneyin.',
      });
    } on MissingPluginException {
      throw const FoodImageException(
        'Kamera veya galeri bu cihazda kullanılamıyor.',
      );
    } on IOException {
      throw const FoodImageException(
        'Fotoğraf okunamadı. Başka bir fotoğraf seçin.',
      );
    } finally {
      await lease?.finish();
    }
  }

  /// A lost selection has no surviving account binding. Discard it rather than
  /// exposing a previous account's photo after Android process recreation.
  Future<FoodImage?> recover() async {
    if (!_supportsLostData) return null;
    final lease = await _cache.begin(images: true, recoveringLostImages: true);
    if (lease == null) return null;
    try {
      final lost = await _picker.retrieveLostData();
      for (final file in lost.files ?? <XFile>[]) {
        await lease.claim(file.path);
      }
      if (lost.exception != null) {
        throw const FoodImageException(
          'Önceki fotoğraf seçimi tamamlanamadı. Yeniden seçin.',
        );
      }
      final files = lost.files ?? [];
      if (files.isEmpty) return null;
      throw const FoodImageException(
        'Uygulama kapandığı için önceki fotoğraf seçimi iptal edildi. Yeniden seçin.',
      );
    } on PlatformException {
      throw const FoodImageException(
        'Önceki fotoğraf geri alınamadı. Yeniden seçin.',
      );
    } finally {
      await lease.finish();
    }
  }

  Future<FoodImage> _read(XFile file) async {
    if (await file.length() > 4 * 1024 * 1024) {
      throw const FoodImageException(
        'Görsel en fazla 4 MiB olabilir. Daha küçük bir fotoğraf seçin.',
      );
    }
    final bytes = BytesBuilder(copy: false);
    await for (final chunk in file.openRead()) {
      if (bytes.length + chunk.length > 4 * 1024 * 1024) {
        throw const FoodImageException('Görsel en fazla 4 MiB olabilir.');
      }
      bytes.add(chunk);
    }
    return await validate(bytes.takeBytes());
  }

  static Future<FoodImage> validate(Uint8List bytes) async {
    if (bytes.isEmpty || bytes.length > 4 * 1024 * 1024) {
      throw const FoodImageException('Görsel en fazla 4 MiB olabilir.');
    }
    final png =
        bytes.length >= 8 &&
        bytes[0] == 137 &&
        bytes[1] == 80 &&
        bytes[2] == 78 &&
        bytes[3] == 71 &&
        bytes[4] == 13 &&
        bytes[5] == 10 &&
        bytes[6] == 26 &&
        bytes[7] == 10;
    final jpeg =
        bytes.length >= 3 &&
        bytes[0] == 255 &&
        bytes[1] == 216 &&
        bytes[2] == 255;
    if (!png && !jpeg) {
      throw const FoodImageException(
        'Yalnız JPEG veya PNG fotoğrafları kullanılabilir.',
      );
    }
    ui.ImmutableBuffer? buffer;
    ui.ImageDescriptor? descriptor;
    ui.Codec? codec;
    try {
      buffer = await ui.ImmutableBuffer.fromUint8List(bytes);
      descriptor = await ui.ImageDescriptor.encoded(buffer);
      if (descriptor.width <= 0 ||
          descriptor.height <= 0 ||
          descriptor.width * descriptor.height > 12000000) {
        throw const FoodImageException(
          'Görsel en fazla 12 megapiksel olabilir.',
        );
      }
      codec = await descriptor.instantiateCodec(
        targetWidth: descriptor.width > 1600 ? 1600 : null,
      );
      if (codec.frameCount != 1) {
        throw const FoodImageException('Hareketli görseller kullanılamaz.');
      }
      final frame = await codec.getNextFrame();
      frame.image.dispose();
      return FoodImage(
        Uint8List.fromList(bytes),
        png ? 'image/png' : 'image/jpeg',
      );
    } on FoodImageException {
      rethrow;
    } catch (_) {
      throw const FoodImageException(
        'Görsel bozuk veya okunamıyor. Başka bir fotoğraf seçin.',
      );
    } finally {
      codec?.dispose();
      descriptor?.dispose();
      buffer?.dispose();
    }
  }
}
