import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:smart_nutrition_mobile/core/files/picker_cache.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_upload_controller.dart';
import 'lab_report_test_support.dart';

const _uuid = '12345678-1234-4123-8123-123456789abc';
const _otherUuid = 'abcdefab-1234-4123-8123-123456789abc';

class _Images extends ImagePicker {
  Future<XFile?> Function()? choose;
  LostDataResponse? lost;
  @override
  Future<XFile?> pickImage({
    required ImageSource source,
    double? maxWidth,
    double? maxHeight,
    int? imageQuality,
    CameraDevice preferredCameraDevice = CameraDevice.rear,
    bool requestFullMetadata = true,
  }) async => choose == null ? null : choose!();
  @override
  Future<LostDataResponse> retrieveLostData() async =>
      lost ?? LostDataResponse.empty();
}

void main() {
  late Directory workspace, root;
  late PickerCache cache;
  Future<File> put(String relative, [String content = 'synthetic']) async {
    final file = File('${root.path}${Platform.pathSeparator}$relative');
    await file.parent.create(recursive: true);
    await file.writeAsString(content);
    return file;
  }

  setUp(() async {
    workspace = await Directory.systemTemp.createTemp('nutrition-cache-test-');
    root = await Directory('${workspace.path}/app-cache').create();
    cache = PickerCache(
      roots: () async => [root],
      platform: PickerCachePlatform.android,
    );
  });
  tearDown(() async {
    await workspace.delete(recursive: true);
  });
  test(
    'lost native result proves completion and cleans a pre-restart gallery input',
    () async {
      final input = await put('$_uuid/photo.png');
      final scaled = await put('scaled_photo.png');
      final folder = await Directory(
        '${root.path}/nutrition-picker-leases',
      ).create();
      await File('${folder.path}/${'c' * 32}.json').writeAsString(
        jsonEncode({
          'version': 1,
          'images': true,
          'completed': false,
          'before': [],
          'returned': [],
        }),
      );
      final native = _Images()
        ..lost = LostDataResponse(
          files: [XFile(scaled.path)],
          type: RetrieveType.image,
        );
      await LabDocumentPicker(
        images: native,
        cache: cache,
        supportsLostData: true,
      ).discardLostSelection();
      expect(await input.exists(), isFalse);
      expect(await scaled.exists(), isFalse);
    },
  );
  test(
    'returned PDF copy is removed; sibling active file and user original stay',
    () async {
      final original = File('${workspace.path}/user-original.pdf');
      await original.writeAsString('%PDF-original');
      final copy = await put('$_uuid/document.pdf', '%PDF-copy');
      final active = await put('$_uuid/other-module.bin');
      final picker = LabDocumentPicker(
        cache: cache,
        pdf: LabPdfFake(),
        pdfPicker: () async => XFile(copy.path),
      );
      expect(
        (await picker.pick(LabDocumentSource.pdf))!.bytes,
        '%PDF-copy'.codeUnits,
      );
      expect(await copy.exists(), isFalse);
      expect(await active.exists(), isTrue);
      expect(await original.exists(), isTrue);
      final fromOriginal = LabDocumentPicker(
        cache: cache,
        pdf: LabPdfFake(),
        pdfPicker: () async => XFile(original.path),
      );
      await fromOriginal.pick(LabDocumentSource.pdf);
      expect(await original.exists(), isTrue);
    },
  );
  test(
    'invalid image and replacement copies are cleaned after reading',
    () async {
      final first = await put('$_uuid/first.gif', 'GIF89a');
      final native = _Images()..choose = () async => XFile(first.path);
      final picker = FoodImagePicker(picker: native, cache: cache);
      await expectLater(
        picker.pick(FoodImageSource.gallery),
        throwsA(isA<FoodImageException>()),
      );
      expect(await first.exists(), isFalse);
      final second = await put('$_otherUuid/second.gif', 'GIF89a');
      native.choose = () async => XFile(second.path);
      await expectLater(
        picker.pick(FoodImageSource.gallery),
        throwsA(isA<FoodImageException>()),
      );
      expect(await second.exists(), isFalse);
    },
  );
  test(
    'cancel cleans newly created camera artifact but preserves pre-existing and unrelated cache',
    () async {
      final old = await put('${_uuid}123.jpg');
      final other = await put('other-module.bin');
      late File cancelled;
      final native = _Images()
        ..choose = () async {
          cancelled = await put('${_otherUuid}987.jpg', '');
          return null;
        };
      expect(
        await FoodImagePicker(
          picker: native,
          cache: cache,
        ).pick(FoodImageSource.camera),
        isNull,
      );
      expect(await cancelled.exists(), isFalse);
      expect(await old.exists(), isTrue);
      expect(await other.exists(), isTrue);
    },
  );
  test(
    'resized gallery result and its newly copied input are both cleaned, no broad UUID sweep',
    () async {
      final lease = (await cache.begin(images: true))!;
      final input = await put('$_uuid/photo.png');
      final scaled = await put('scaled_photo.png');
      final unrelated = await put('$_otherUuid/unrelated.pdf');
      final otherScaled = await put('scaled_other-module.png');
      await lease.claim(scaled.path);
      expect(await input.exists(), isTrue);
      expect(await scaled.exists(), isTrue);
      expect(await cache.begin(images: false), isNull);
      await lease.finish();
      await lease.finish();
      expect(await input.exists(), isFalse);
      expect(await scaled.exists(), isFalse);
      expect(await unrelated.exists(), isTrue);
      expect(await otherScaled.exists(), isTrue);
    },
  );
  test(
    'lost results are discarded by both modules without restoring prior account data',
    () async {
      final copy = await put('$_uuid/lost.png');
      final native = _Images()
        ..lost = LostDataResponse(
          files: [XFile(copy.path)],
          type: RetrieveType.image,
        );
      final food = FoodImagePicker(
        picker: native,
        cache: cache,
        supportsLostData: true,
      );
      await expectLater(food.recover(), throwsA(isA<FoodImageException>()));
      expect(await copy.exists(), isFalse);
      final lab = await put('$_otherUuid/lost.png');
      native.lost = LostDataResponse(
        files: [XFile(lab.path)],
        type: RetrieveType.image,
      );
      await LabDocumentPicker(
        images: native,
        cache: cache,
        supportsLostData: true,
      ).discardLostSelection();
      expect(await lab.exists(), isFalse);
    },
  );
  test(
    'private interrupted lease marker is recovered only after callback/read completes',
    () async {
      final orphan = await put('$_uuid/orphan.pdf');
      final unrelated = await put('other-module.bin');
      final folder = await Directory(
        '${root.path}/nutrition-picker-leases',
      ).create();
      final marker = File('${folder.path}/${'a' * 32}.json');
      await marker.writeAsString(
        jsonEncode({
          'version': 1,
          'images': false,
          'before': [],
          'returned': [orphan.path],
        }),
      );
      final lease = (await cache.begin(images: false))!;
      expect(await orphan.exists(), isTrue);
      await lease.finish();
      expect(await orphan.exists(), isFalse);
      expect(await marker.exists(), isFalse);
      expect(await unrelated.exists(), isTrue);
    },
  );
  test(
    'links, traversal, similar prefix and arbitrary cache files never authorize deletion',
    () async {
      final original = File('${workspace.path}/original.pdf');
      await original.writeAsString('synthetic');
      final arbitrary = await put('other-module.pdf');
      final sibling = File('${root.path}-other/file.pdf');
      await sibling.parent.create();
      await sibling.writeAsString('synthetic');
      final lease = (await cache.begin(images: false))!;
      await lease.claim(original.path);
      await lease.claim(arbitrary.path);
      await lease.claim(sibling.path);
      await lease.claim('${root.path}/../original.pdf');
      await lease.finish();
      expect(await original.exists(), isTrue);
      expect(await arbitrary.exists(), isTrue);
      expect(await sibling.exists(), isTrue);
    },
  );
  test(
    'uncompleted native operation without a returned copy is preserved, not guessed stale',
    () async {
      final camera = await put('${_uuid}555.jpg');
      final folder = await Directory(
        '${root.path}/nutrition-picker-leases',
      ).create();
      final marker = File('${folder.path}/${'b' * 32}.json');
      await marker.writeAsString(
        jsonEncode({
          'version': 1,
          'images': true,
          'completed': false,
          'before': [],
          'returned': [],
        }),
      );
      final lease = (await cache.begin(images: false))!;
      await lease.finish();
      expect(await camera.exists(), isTrue);
      expect(await marker.exists(), isTrue);
    },
  );
  test(
    'a symbolic link in the plugin-shaped cache cannot delete its target',
    () async {
      final original = File('${workspace.path}/user-original.pdf');
      await original.writeAsString('synthetic');
      final folder = await Directory('${root.path}/$_uuid').create();
      final link = Link('${folder.path}/linked.pdf');
      try {
        await link.create(original.path);
      } on FileSystemException {
        markTestSkipped(
          'This host does not grant symbolic-link creation; Android probe covers it.',
        );
        return;
      }
      final lease = (await cache.begin(images: false))!;
      await lease.claim(link.path);
      await lease.finish();
      expect(await link.exists(), isTrue);
      expect(await original.exists(), isTrue);
    },
  );
  test(
    'late native PDF selection after account change still cleans the copy',
    () async {
      final selected = await put('$_uuid/late.pdf', '%PDF-synthetic');
      final pending = Completer<XFile?>();
      final picker = LabDocumentPicker(
        cache: cache,
        pdf: LabPdfFake(),
        pdfPicker: () => pending.future,
      );
      final session = LabSession();
      final dietitians = LabDietitianFake(session);
      final api = LabTestApi(session, dietitians);
      final controller = LabUploadController(api, dietitians);
      final selection = picker.pick(LabDocumentSource.pdf);
      session.changeOwner();
      pending.complete(XFile(selected.path));
      controller.select(await selection);
      expect(await selected.exists(), isFalse);
      expect(controller.document, isNull);
      expect(api.uploads, 0);
      controller.dispose();
      session.dispose();
    },
  );
}
