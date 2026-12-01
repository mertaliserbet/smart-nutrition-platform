import 'dart:async';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data';
import 'dart:ui' as ui;
import 'package:file_selector/file_selector.dart';
import 'package:flutter/services.dart';
import 'package:image_picker/image_picker.dart';
import 'package:pdfx/pdfx.dart';
import '../../core/files/picker_cache.dart';

enum LabDocumentSource { camera, gallery, pdf }

class LabDocumentException implements Exception {
  const LabDocumentException(this.message);
  final String message;
}

class LabSelectedDocument {
  LabSelectedDocument({
    required Uint8List bytes,
    required this.name,
    required this.mediaType,
    required this.pages,
    required Uint8List preview,
  }) : bytes = Uint8List.fromList(bytes).asUnmodifiableView(),
       preview = Uint8List.fromList(preview).asUnmodifiableView();
  final Uint8List bytes, preview;
  final String name, mediaType;
  final int pages;
}

class LabPdfReader {
  Future<({int pages, Uint8List preview})> read(
    Uint8List bytes, {
    int page = 1,
  }) async {
    // Own private file only: openData in the native plugin leaves its own cache
    // copy. Keeping this lifecycle explicit lets us remove ours in every outcome.
    final directory = await Directory.systemTemp.createTemp('lab-preview-m12-');
    final file = File('${directory.path}${Platform.pathSeparator}document.pdf');
    PdfDocument? document;
    PdfPage? pdfPage;
    try {
      await file.writeAsBytes(bytes, flush: true);
      document = await PdfDocument.openFile(file.path);
      if (document.pagesCount < 1 || document.pagesCount > 20) {
        throw const LabDocumentException('PDF en fazla 20 sayfa olabilir.');
      }
      if (page < 1 || page > document.pagesCount) {
        throw const LabDocumentException('PDF sayfası bulunamadı.');
      }
      pdfPage = await document.getPage(page);
      if (!pdfPage.width.isFinite ||
          !pdfPage.height.isFinite ||
          pdfPage.width <= 0 ||
          pdfPage.height <= 0) {
        throw const LabDocumentException('PDF sayfası okunamıyor.');
      }
      final scale = 1200 / max(pdfPage.width, pdfPage.height);
      final image = await pdfPage.render(
        width: max(1, pdfPage.width * scale),
        height: max(1, pdfPage.height * scale),
        format: PdfPageImageFormat.png,
        backgroundColor: '#FFFFFF',
      );
      if (image == null) {
        throw const LabDocumentException('PDF önizlemesi oluşturulamadı.');
      }
      return (pages: document.pagesCount, preview: image.bytes);
    } on LabDocumentException {
      rethrow;
    } catch (_) {
      throw const LabDocumentException(
        'PDF açılamadı. Şifreli veya bozuk belgeler yüklenemez.',
      );
    } finally {
      try {
        await pdfPage?.close();
      } finally {
        try {
          await document?.close();
        } finally {
          if (await file.exists()) await file.delete();
          if (await directory.exists()) await directory.delete();
        }
      }
    }
  }
}

class LabDocumentPicker {
  LabDocumentPicker({
    ImagePicker? images,
    Future<XFile?> Function()? pdfPicker,
    LabPdfReader? pdf,
    PickerCache? cache,
    bool? supportsLostData,
  }) : _images = images ?? ImagePicker(),
       _pdfPicker = pdfPicker ?? _pickPdf,
       pdf = pdf ?? LabPdfReader(),
       _cache = cache ?? PickerCache.shared,
       _supportsLostData = supportsLostData ?? Platform.isAndroid;
  final ImagePicker _images;
  final Future<XFile?> Function() _pdfPicker;
  final LabPdfReader pdf;
  final PickerCache _cache;
  final bool _supportsLostData;
  bool _busy = false;
  static Future<XFile?> _pickPdf() => openFile(
    acceptedTypeGroups: [
      const XTypeGroup(
        label: 'PDF',
        extensions: ['pdf'],
        mimeTypes: ['application/pdf'],
        uniformTypeIdentifiers: ['com.adobe.pdf'],
      ),
    ],
  );
  Future<LabSelectedDocument?> pick(LabDocumentSource source) async {
    if (_busy) throw const LabDocumentException('Belge seçimi zaten açık.');
    _busy = true;
    XFile? file;
    PickerCacheLease? lease;
    try {
      lease = await _cache.begin(images: source != LabDocumentSource.pdf);
      if (lease == null) {
        throw const LabDocumentException(
          'Belge veya fotoğraf seçimi zaten açık.',
        );
      }
      file = source == LabDocumentSource.pdf
          ? await _pdfPicker()
          : await _images.pickImage(
              source: source == LabDocumentSource.camera
                  ? ImageSource.camera
                  : ImageSource.gallery,
              requestFullMetadata: false,
            );
      if (file == null) return null;
      await lease.claim(file.path);
      if (await file.length() > 20 * 1024 * 1024) {
        throw const LabDocumentException('Belge en fazla 20 MiB olabilir.');
      }
      final data = BytesBuilder(copy: false);
      await for (final chunk in file.openRead()) {
        if (data.length + chunk.length > 20 * 1024 * 1024) {
          throw const LabDocumentException('Belge en fazla 20 MiB olabilir.');
        }
        data.add(chunk);
      }
      return await validate(
        data.takeBytes(),
        name: file.name,
        expectPdf: source == LabDocumentSource.pdf,
      );
    } on LabDocumentException {
      rethrow;
    } on PlatformException catch (e) {
      throw LabDocumentException(switch (e.code) {
        'camera_access_denied' || 'camera_access_restricted' =>
          'Kamera izni verilmedi. Galeriden fotoğraf veya cihazdan PDF seçebilirsiniz.',
        'photo_access_denied' || 'photo_access_restricted' =>
          'Fotoğraf erişim izni verilmedi. Ayarlardan izinleri kontrol edin.',
        _ => 'Belge seçilemedi. Yeniden deneyin.',
      });
    } on MissingPluginException {
      throw const LabDocumentException(
        'Belge seçimi bu cihazda kullanılamıyor.',
      );
    } on IOException {
      throw const LabDocumentException(
        'Belge okunamadı. Başka bir dosya seçin.',
      );
    } finally {
      _busy = false;
      await lease?.finish();
    }
  }

  Future<LabSelectedDocument> validate(
    Uint8List bytes, {
    String name = 'Belge',
    bool expectPdf = false,
  }) async {
    if (bytes.isEmpty) {
      throw const LabDocumentException('Boş belge yüklenemez.');
    }
    if (bytes.length > 20 * 1024 * 1024) {
      throw const LabDocumentException('Belge en fazla 20 MiB olabilir.');
    }
    final isPdf =
        bytes.length >= 5 && String.fromCharCodes(bytes.take(5)) == '%PDF-';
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
    if (expectPdf && !isPdf || !isPdf && !png && !jpeg) {
      throw const LabDocumentException(
        'Yalnız PDF, JPEG veya PNG belgeleri kullanılabilir.',
      );
    }
    if (isPdf) {
      final result = await pdf.read(bytes);
      if (result.pages < 1 || result.pages > 20 || result.preview.isEmpty) {
        throw const LabDocumentException(
          'PDF 1–20 sayfa olmalı ve önizlenebilmelidir.',
        );
      }
      return LabSelectedDocument(
        bytes: bytes,
        name: name,
        mediaType: 'application/pdf',
        pages: result.pages,
        preview: result.preview,
      );
    }
    ui.ImmutableBuffer? buffer;
    ui.ImageDescriptor? descriptor;
    ui.Codec? codec;
    ui.Image? frame;
    try {
      buffer = await ui.ImmutableBuffer.fromUint8List(bytes);
      descriptor = await ui.ImageDescriptor.encoded(buffer);
      if (descriptor.width <= 0 ||
          descriptor.height <= 0 ||
          descriptor.width * descriptor.height > 40000000) {
        throw const LabDocumentException(
          'Görüntü en fazla 40 megapiksel olabilir.',
        );
      }
      final scale = min(1, 1200 / max(descriptor.width, descriptor.height));
      codec = await descriptor.instantiateCodec(
        targetWidth: max(1, (descriptor.width * scale).round()),
        targetHeight: max(1, (descriptor.height * scale).round()),
      );
      if (codec.frameCount != 1) {
        throw const LabDocumentException('Hareketli görüntüler kullanılamaz.');
      }
      frame = (await codec.getNextFrame()).image;
      final preview = await frame.toByteData(format: ui.ImageByteFormat.png);
      if (preview == null) {
        throw const LabDocumentException('Görüntü önizlenemedi.');
      }
      return LabSelectedDocument(
        bytes: bytes,
        name: name,
        mediaType: png ? 'image/png' : 'image/jpeg',
        pages: 1,
        preview: preview.buffer.asUint8List(),
      );
    } on LabDocumentException {
      rethrow;
    } catch (_) {
      throw const LabDocumentException('Görüntü bozuk veya okunamıyor.');
    } finally {
      frame?.dispose();
      codec?.dispose();
      descriptor?.dispose();
      buffer?.dispose();
    }
  }

  Future<void> discardLostSelection() async {
    if (!_supportsLostData) return;
    final lease = await _cache.begin(images: true, recoveringLostImages: true);
    if (lease == null) return;
    try {
      final lost = await _images.retrieveLostData();
      for (final file in lost.files ?? <XFile>[]) {
        await lease.claim(file.path);
      }
    } on PlatformException {
      /* No restoration without an account binding. */
    } finally {
      await lease.finish();
    }
  }
}
