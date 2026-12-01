import 'package:smart_nutrition_mobile/core/network/document_download.dart';
import 'package:smart_nutrition_mobile/features/dietitians/dietitian_api.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_report_models.dart';
import 'package:smart_nutrition_mobile/features/lab_reports/lab_reports_api.dart';
import 'lab_report_test_support.dart';

LabReportSummaryResponse historyReport({
  String id = labId,
  String status = 'clean',
  String? processing,
  bool manual = false,
}) => LabReportSummaryResponse({
  ...labSummary(status: status, mime: 'image/png', size: labPng().length),
  'id': id,
  'processingStatus': processing,
  if (manual) ...{'source': 'manual', 'document': null},
});

class HistoryDietitians extends LabDietitianFake {
  HistoryDietitians(super.session);
  List<RelationshipResponse> ended = [];
  int endedTotal = 0;
  @override
  Future<DietitianPage<RelationshipResponse>> relationships({
    required String status,
    int page = 1,
  }) async {
    if (status == 'ended') return (items: ended, totalCount: endedTotal);
    return super.relationships(status: status, page: page);
  }
}

class HistoryApi extends LabTestApi {
  HistoryApi(super.session, super.dietitians) {
    current = historyReport();
  }
  List<LabReportSummaryResponse> reports = [historyReport()];
  int total = 1, lists = 0, deletes = 0, downloads = 0;
  final pages = <int>[];
  final sourcePages = <int, List<LabReportSummaryResponse>>{};
  Future<({List<LabReportSummaryResponse> items, int totalCount})>? pendingList;
  Future<void>? pendingRemove;
  Future<DownloadedDocument>? pendingDownload;
  bool missing = false, listFails = false, shareFails = false;
  @override
  Future<({List<LabReportSummaryResponse> items, int totalCount})> list({
    int page = 1,
  }) async {
    lists++;
    pages.add(page);
    if (listFails) throw const LabApiException('Bağlantı kurulamadı.');
    return pendingList ??
        (items: sourcePages[page] ?? reports, totalCount: total);
  }

  @override
  Future<void> delete(String id) async {
    deletes++;
    if (failure != null) throw failure!;
    if (pendingRemove != null) await pendingRemove;
    reports = [];
    total = 0;
    missing = true;
  }

  @override
  Future<LabReportSummaryResponse> get(String id) async {
    reads++;
    if (missing) throw const LabApiException('Bulunamadı.', status: 404);
    return current;
  }

  @override
  Future<DownloadedDocument> download(ApiDocumentDownload request) async {
    downloads++;
    if (failure != null) throw failure!;
    return pendingDownload ?? DownloadedDocument(labPng(), 'image/png');
  }

  @override
  Future<LabReportShareResponse> sharing(
    String report,
    String relationship,
  ) async {
    if (shareFails) throw const LabApiException('Durum doğrulanamadı.');
    return sharingState;
  }
}
