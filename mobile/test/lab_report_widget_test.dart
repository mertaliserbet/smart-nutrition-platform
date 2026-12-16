import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:smart_nutrition_mobile/features/auth/auth_session.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_document_picker.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_page.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_controller.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_sharing_sheet.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_upload_controller.dart';
import 'lab_report_test_support.dart';

class _Images extends ImagePicker {
  XFile? value;
  PlatformException? failure;
  ImageSource? source;
  @override
  Future<XFile?> pickImage({
    required ImageSource source,
    double? maxWidth,
    double? maxHeight,
    int? imageQuality,
    CameraDevice preferredCameraDevice = CameraDevice.rear,
    bool requestFullMetadata = true,
  }) async {
    this.source = source;
    expect(maxWidth, isNull);
    expect(maxHeight, isNull);
    expect(imageQuality, isNull);
    expect(requestFullMetadata, isFalse);
    if (failure != null) throw failure!;
    return value;
  }
}

void main() {
  testWidgets(
    'camera/gallery preserve original bytes, cancel and denied permission',
    (tester) async {
      final images = _Images();
      final pdf = LabPdfFake();
      final picker = LabDocumentPicker(images: images, pdf: pdf);
      expect(await picker.pick(LabDocumentSource.gallery), isNull);
      images.failure = PlatformException(code: 'camera_access_denied');
      await expectLater(
        picker.pick(LabDocumentSource.camera),
        throwsA(
          isA<LabDocumentException>().having(
            (e) => e.message,
            'permission',
            contains('Kamera izni'),
          ),
        ),
      );
      images.failure = null;
      images.value = XFile.fromData(labPng(), name: 'synthetic.png');
      final selected = await tester.runAsync(
        () => picker.pick(LabDocumentSource.camera),
      );
      expect(selected!.bytes, labPng());
      expect(selected.mediaType, 'image/png');
      expect(images.source, ImageSource.camera);
    },
  );
  testWidgets('PDF selection actual bytes and 20-page bound are validated', (
    tester,
  ) async {
    final pdf = LabPdfFake();
    final picker = LabDocumentPicker(
      pdf: pdf,
      pdfPicker: () async => XFile.fromData(
        Uint8List.fromList('%PDF-1.4 synthetic'.codeUnits),
        name: 'fake.pdf',
      ),
    );
    expect(
      (await tester.runAsync(() => picker.pick(LabDocumentSource.pdf)))!.pages,
      1,
    );
    pdf.pages = 20;
    expect(
      (await picker.validate(
        Uint8List.fromList('%PDF-1.4 synthetic'.codeUnits),
      )).pages,
      20,
    );
    pdf.pages = 21;
    await expectLater(
      picker.validate(Uint8List.fromList('%PDF-1.4 synthetic'.codeUnits)),
      throwsA(isA<LabDocumentException>()),
    );
    pdf.pages = 1;
    pdf.rejected = true;
    await expectLater(
      picker.validate(Uint8List.fromList('%PDF-1.4 broken'.codeUnits)),
      throwsA(isA<LabDocumentException>()),
    );
  });
  testWidgets(
    'format, empty, size and mismatched PDF selection fail before upload',
    (tester) async {
      final picker = LabDocumentPicker(pdf: LabPdfFake());
      for (final bytes in [
        Uint8List(0),
        Uint8List(20 * 1024 * 1024 + 1),
        Uint8List.fromList([71, 73, 70, 56]),
      ]) {
        await expectLater(
          picker.validate(bytes),
          throwsA(isA<LabDocumentException>()),
        );
      }
      await expectLater(
        picker.validate(labPng(), expectPdf: true),
        throwsA(isA<LabDocumentException>()),
      );
    },
  );
  for (final dark in [false, true]) {
    testWidgets(
      'upload page preview/remove/replace without upload; dark=$dark',
      (tester) async {
        final oldHitTestPolicy = WidgetController.hitTestWarningShouldBeFatal;
        WidgetController.hitTestWarningShouldBeFatal = true;
        addTearDown(
          () => WidgetController.hitTestWarningShouldBeFatal = oldHitTestPolicy,
        );
        Future<void> reveal(Finder target, double delta) async {
          // Sliver child construction/cache presence is not evidence that the
          // actual control can receive a tap, especially at large text scales.
          for (
            var i = 0;
            i < 30 && target.hitTestable().evaluate().isEmpty;
            i++
          ) {
            await tester.drag(find.byType(Scrollable).first, Offset(0, -delta));
            await tester.pumpAndSettle();
          }
          expect(target.hitTestable(), findsOneWidget);
        }

        tester.view.physicalSize = const Size(340, 850);
        tester.view.devicePixelRatio = 1;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);
        final s = LabSession();
        final d = LabDietitianFake(s);
        final api = LabTestApi(s, d);
        final picker = LabPickerFake()..next = selectedLab();
        addTearDown(s.dispose);
        await tester.pumpWidget(
          MaterialApp(
            theme: dark ? ThemeData.dark() : ThemeData.light(),
            builder: (context, child) => MediaQuery(
              data: MediaQuery.of(
                context,
              ).copyWith(textScaler: const TextScaler.linear(1.5)),
              child: child!,
            ),
            home: LabReportsPage(api: api, dietitianApi: d, picker: picker),
          ),
        );
        await tester.pumpAndSettle();
        await reveal(find.text('PDF seç'), 200);
        await tester.tap(find.text('PDF seç'));
        await tester.pumpAndSettle();
        expect(api.uploads, 0);
        expect(picker.sources, [LabDocumentSource.pdf]);
        await reveal(find.text('Seçilen belgeyi kaldır'), 200);
        expect(find.byType(Image), findsOneWidget);
        expect(tester.takeException(), isNull);

        picker.next = selectedLab(mime: 'image/png');
        await reveal(find.text('Galeriden seç'), -200);
        await tester.tap(find.text('Galeriden seç'));
        await tester.pumpAndSettle();
        await reveal(find.text('Seçilen belgeyi kaldır'), 200);
        expect(find.byTooltip('Önceki PDF sayfası'), findsNothing);
        expect(picker.sources, [
          LabDocumentSource.pdf,
          LabDocumentSource.gallery,
        ]);
        await reveal(find.text('Fotoğraf çek'), -200);
        await tester.tap(find.text('Fotoğraf çek'));
        await tester.pumpAndSettle();
        expect(picker.sources.last, LabDocumentSource.camera);
        await reveal(find.text('Seçilen belgeyi kaldır'), 200);
        expect(api.uploads, 0);
        await tester.tap(find.text('Seçilen belgeyi kaldır'));
        await tester.pumpAndSettle();
        expect(find.byType(Image), findsNothing);
        expect(api.uploads, 0);
        await tester.pumpWidget(const SizedBox());
      },
    );
  }
  testWidgets(
    'one reviewed consent enables sharing; a report can then be hidden',
    (tester) async {
      final s = LabSession();
      final d = LabDietitianFake(s);
      final api = LabTestApi(s, d);
      final c = LabSharingController(api, d, labRelationship, reportId: labId);
      addTearDown(s.dispose);
      await tester.pumpWidget(
        MaterialApp(
          home: Scaffold(body: LabSharingSheet(controller: c)),
        ),
      );
      await tester.pumpAndSettle();
      expect(api.consentCreates, 0);
      expect(api.grants, 0);
      final enable = find.widgetWithText(FilledButton, 'Onayla ve paylaş');
      await tester.scrollUntilVisible(
        enable,
        200,
        scrollable: find.byType(Scrollable).first,
      );
      expect(tester.widget<FilledButton>(enable).onPressed, isNull);
      await tester.tap(find.byType(CheckboxListTile).first);
      await tester.pumpAndSettle();
      await tester.tap(enable);
      await tester.pumpAndSettle();
      expect(api.consentCreates, 1);
      expect(api.grants, 1);
      expect(api.shareWrites, 0);
      final hide = find.widgetWithText(SwitchListTile, 'Diyetisyenimden gizle');
      await tester.scrollUntilVisible(
        hide,
        200,
        scrollable: find.byType(Scrollable).first,
      );
      expect(tester.widget<SwitchListTile>(hide).value, isFalse);
      await tester.tap(hide);
      await tester.pumpAndSettle();
      expect(api.shareWrites, 1);
      expect(tester.widget<SwitchListTile>(hide).value, isTrue);
      await tester.pumpWidget(const SizedBox());
    },
  );
  testWidgets('background and account change hide selected document', (
    tester,
  ) async {
    final s = LabSession();
    final d = LabDietitianFake(s);
    final api = LabTestApi(s, d);
    final c = LabUploadController(api, d)..select(selectedLab());
    addTearDown(s.dispose);
    await tester.pumpWidget(
      AuthSessionScope(
        session: s,
        child: MaterialApp(
          home: LabReportsPage(controller: c, picker: LabPickerFake()),
        ),
      ),
    );
    await tester.pumpAndSettle();
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    await tester.pumpAndSettle();
    expect(
      find.textContaining('Belge ve paylaşım bilgileri gizlendi'),
      findsOneWidget,
    );
    s.changeOwner();
    await tester.pumpAndSettle();
    expect(c.document, isNull);
    tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await tester.pumpAndSettle();
    expect(find.byType(Image), findsNothing);
    await tester.pumpWidget(const SizedBox());
  });
}
