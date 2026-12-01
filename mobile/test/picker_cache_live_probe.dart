// Opt-in Android cache verification. Real path_provider/filesystem/decoding;
// synthetic picker handoff only. No user data, API, camera UI or database.
import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'package:flutter/material.dart';
import 'package:flutter/foundation.dart' show debugPrintSynchronously;
import 'package:image_picker/image_picker.dart';
import 'package:path_provider/path_provider.dart';
import 'package:smart_nutrition_mobile/core/files/picker_cache.dart';
import 'package:smart_nutrition_mobile/features/food_analyses/food_image_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_upload_controller.dart';
import 'lab_report_test_support.dart';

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

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  final created = <Directory>[];
  final looseFiles = <File>[];
  var stage = 'startup';
  void check(bool condition, String code) {
    if (!condition) throw StateError(code);
  }

  String uuid() {
    final hex = List.generate(
      16,
      (_) => Random.secure().nextInt(256).toRadixString(16).padLeft(2, '0'),
    ).join();
    return '${hex.substring(0, 8)}-${hex.substring(8, 12)}-${hex.substring(12, 16)}-${hex.substring(16, 20)}-${hex.substring(20)}';
  }

  try {
    check(
      Platform.isAndroid && const bool.fromEnvironment('M131_CACHE_PROBE'),
      'android_opt_in_required',
    );
    final root = await getTemporaryDirectory();
    debugPrintSynchronously(
      'M131_CACHE_ROOT ${jsonEncode({'native': root.path, 'canonical': await root.resolveSymbolicLinks(), 'dartTemp': Directory.systemTemp.path})}',
    );
    Future<Directory> folder() async {
      final directory = Directory('${root.path}/${uuid()}');
      check(!await directory.exists(), 'unique_fixture');
      await directory.create();
      created.add(directory);
      return directory;
    }

    final originals = await root.createTemp('m131-fixtures-');
    created.add(originals);
    final original = File('${originals.path}/synthetic-original.pdf');
    await original.writeAsString('%PDF-synthetic');
    runApp(
      const MaterialApp(
        home: Scaffold(body: Center(child: Text('Sentetik cache doğrulaması'))),
      ),
    );
    stage = 'pdf';
    final pdfDirectory = await folder();
    final copy = File('${pdfDirectory.path}/synthetic.pdf');
    await copy.writeAsString('%PDF-synthetic');
    final selected = await LabDocumentPicker(
      pdf: LabPdfFake(),
      pdfPicker: () async => XFile(copy.path),
    ).pick(LabDocumentSource.pdf);
    check(
      selected != null && !await copy.exists() && await original.exists(),
      'pdf_copy_cleanup',
    );
    stage = 'food';
    final foodDirectory = await folder();
    final image = File('${foodDirectory.path}/synthetic.png');
    await image.writeAsBytes(labPng());
    final native = _Images()..choose = () async => XFile(image.path);
    check(
      await FoodImagePicker(picker: native).pick(FoodImageSource.gallery) !=
          null,
      'food_decoded',
    );
    check(!await image.exists(), 'food_copy_cleanup');
    stage = 'cancel';
    late File cancelled;
    native.choose = () async {
      cancelled = File('${root.path}/${uuid()}987654321.jpg');
      looseFiles.add(cancelled);
      await cancelled.writeAsString('');
      return null;
    };
    check(
      await FoodImagePicker(picker: native).pick(FoodImageSource.camera) ==
          null,
      'cancel_result',
    );
    check(!await cancelled.exists(), 'cancel_cleanup');
    stage = 'scaled';
    late File scaled, input;
    native.choose = () async {
      final directory = await folder();
      final name = '${uuid()}.png';
      input = File('${directory.path}/$name');
      await input.writeAsBytes(labPng());
      scaled = File('${root.path}/scaled_$name');
      looseFiles.add(scaled);
      await scaled.writeAsBytes(labPng());
      return XFile(scaled.path);
    };
    await FoodImagePicker(picker: native).pick(FoodImageSource.gallery);
    check(
      !await scaled.exists() && !await input.exists(),
      'scaled_and_input_cleanup',
    );
    stage = 'lost';
    final lostDirectory = await folder();
    final lost = File('${lostDirectory.path}/lost.png');
    await lost.writeAsBytes(labPng());
    native.lost = LostDataResponse(
      files: [XFile(lost.path)],
      type: RetrieveType.image,
    );
    await LabDocumentPicker(images: native).discardLostSelection();
    check(!await lost.exists(), 'lost_cleanup');
    stage = 'active';
    final pendingDirectory = await folder();
    final pendingFile = File('${pendingDirectory.path}/pending.pdf');
    await pendingFile.writeAsString('%PDF-synthetic');
    final lease = (await PickerCache.shared.begin(images: false))!;
    await lease.claim(pendingFile.path);
    check(
      await PickerCache.shared.begin(images: true) == null &&
          await pendingFile.exists(),
      'active_protected',
    );
    await lease.finish();
    check(!await pendingFile.exists(), 'active_released');
    stage = 'link';
    final linkDirectory = await folder();
    final link = Link('${linkDirectory.path}/linked.pdf');
    await link.create(original.path);
    final guarded = (await PickerCache.shared.begin(images: false))!;
    await guarded.claim(link.path);
    await guarded.finish();
    check(await link.exists() && await original.exists(), 'link_protected');
    await link.delete();
    stage = 'owner';
    final lateDirectory = await folder();
    final lateFile = File('${lateDirectory.path}/late.pdf');
    await lateFile.writeAsString('%PDF-synthetic');
    final pending = Completer<XFile?>();
    final picker = LabDocumentPicker(
      pdf: LabPdfFake(),
      pdfPicker: () => pending.future,
    );
    final session = LabSession();
    final dietitians = LabDietitianFake(session);
    final api = LabTestApi(session, dietitians);
    final flow = LabUploadController(api, dietitians);
    final future = picker.pick(LabDocumentSource.pdf);
    session.changeOwner();
    pending.complete(XFile(lateFile.path));
    flow.select(await future);
    check(
      flow.document == null && !await lateFile.exists() && api.uploads == 0,
      'owner_cleanup',
    );
    flow.dispose();
    session.dispose();
    check(await original.exists(), 'user_original_preserved');
    debugPrintSynchronously(
      'M131_CACHE_RESULT ${jsonEncode({'ok': true, 'nativeCache': root.path, 'dartTemp': Directory.systemTemp.path, 'pdf': true, 'food': true, 'cancel': true, 'scaledInput': true, 'lost': true, 'active': true, 'symlink': true, 'owner': true, 'originalPreserved': true, 'picker': 'synthetic-handoff'})}',
    );
  } catch (e) {
    debugPrintSynchronously(
      'M131_CACHE_RESULT ${jsonEncode({'ok': false, 'stage': stage, 'code': e is StateError ? e.message : e.runtimeType.toString()})}',
    );
  } finally {
    for (final file in looseFiles) {
      if (await file.exists()) await file.delete();
    }
    for (final directory in created) {
      if (await directory.exists()) await directory.delete(recursive: true);
    }
  }
}
