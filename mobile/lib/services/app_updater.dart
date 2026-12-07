import 'dart:convert';
import 'dart:io';
import 'l10n.dart';

import 'package:crypto/crypto.dart' as hash;
import 'package:cryptography/cryptography.dart';
import 'package:http/http.dart' as http;
import 'package:open_filex/open_filex.dart';
import 'package:package_info_plus/package_info_plus.dart';
import 'package:path_provider/path_provider.dart';

import 'update_key.dart';

class UpdateException implements Exception {
  UpdateException(this.message);
  final String message;
  @override
  String toString() => message;
}

class AppUpdateInfo {
  const AppUpdateInfo({required this.version, required this.versionCode, required this.url, required this.sha256, this.notes, this.size});

  final String version;
  final int versionCode;
  final Uri url;
  final String sha256;
  final String? notes;
  final int? size;
}

/// Telefon uygulamasının kendi güncellemesi. Bilgisayarla aynı imzalı manifesti kullanır:
/// manifest.json + manifest.json.sig (Ed25519). İmza ve APK özeti doğrulanmadan kurulum yapılmaz.
class AppUpdater {
  AppUpdater({http.Client? client, String? publicKeyBase64})
      : _http = client ?? http.Client(),
        _publicKey = base64Decode(publicKeyBase64 ?? updatePublicKeyBase64);

  final http.Client _http;
  final List<int> _publicKey;

  static Future<(String version, int build)> current() async {
    final info = await PackageInfo.fromPlatform();
    return (info.version, int.tryParse(info.buildNumber) ?? 0);
  }

  /// İmzayı doğrular ve manifesti döndürür.
  Future<Map<String, dynamic>> fetchManifest(String feedUrl) async {
    final uri = Uri.tryParse(feedUrl);
    if (uri == null || uri.scheme != 'https') throw UpdateException(t('Güncelleme adresi https:// ile başlamalı.', 'The update address must start with https://.'));
    final m = await _http.get(uri).timeout(const Duration(seconds: 20));
    final s = await _http.get(Uri.parse('$feedUrl.sig')).timeout(const Duration(seconds: 20));
    if (m.statusCode != 200 || s.statusCode != 200) throw UpdateException(t('Güncelleme bilgisi alınamadı (HTTP ${m.statusCode}).', "Couldn't get update info (HTTP ${m.statusCode})."));
    if (!await verify(m.bodyBytes, s.body.trim())) {
      throw UpdateException(t('Güncelleme imzası geçersiz. Güvenlik nedeniyle reddedildi.', 'The update signature is invalid. Rejected for safety.'));
    }
    return jsonDecode(utf8.decode(m.bodyBytes)) as Map<String, dynamic>;
  }

  Future<bool> verify(List<int> data, String signatureB64) async {
    try {
      return await Ed25519().verify(
        data,
        signature: Signature(base64Decode(signatureB64), publicKey: SimplePublicKey(_publicKey, type: KeyPairType.ed25519)),
      );
    } catch (_) {
      return false;
    }
  }

  /// Yeni sürüm varsa bilgisini, yoksa null döner.
  Future<AppUpdateInfo?> check(String feedUrl, {required int currentBuild}) async {
    final manifest = await fetchManifest(feedUrl);
    final a = manifest['android'];
    if (a is! Map<String, dynamic>) return null;
    final code = a['versionCode'] as int? ?? 0;
    if (code <= currentBuild) return null;
    final url = Uri.parse(feedUrl).resolve(a['url'] as String);
    if (url.scheme != 'https') throw UpdateException(t('APK adresi https olmalı.', 'The APK address must be https.'));
    return AppUpdateInfo(
      version: a['version'] as String? ?? '?',
      versionCode: code,
      url: url,
      sha256: (a['sha256'] as String).toLowerCase(),
      notes: manifest['notes'] as String?,
      size: a['size'] as int?,
    );
  }

  /// APK'yı indirir ve özetini doğrular.
  Future<File> download(AppUpdateInfo info, {void Function(double progress)? onProgress}) async {
    final dir = await getTemporaryDirectory();
    final file = File('${dir.path}/Pock-${info.version}.apk');
    final resp = await _http.send(http.Request('GET', info.url));
    if (resp.statusCode != 200) throw UpdateException(t('İndirme başarısız (HTTP ${resp.statusCode}).', 'Download failed (HTTP ${resp.statusCode}).'));
    final total = resp.contentLength ?? info.size ?? 0;
    final sink = file.openWrite();
    var received = 0;
    await for (final chunk in resp.stream) {
      sink.add(chunk);
      received += chunk.length;
      if (total > 0) onProgress?.call(received / total);
    }
    await sink.close();

    final digest = hash.sha256.convert(await file.readAsBytes()).toString();
    if (digest != info.sha256) {
      await file.delete();
      throw UpdateException(t('İndirilen dosyanın özeti tutmuyor. Güvenlik nedeniyle silindi.', "The downloaded file doesn't match. Deleted for safety."));
    }
    return file;
  }

  /// Android kurulum ekranını açar (kullanıcı "Güncelle" der).
  Future<void> install(File apk) async {
    final r = await OpenFilex.open(apk.path, type: 'application/vnd.android.package-archive');
    if (r.type != ResultType.done) throw UpdateException(t('Kurulum ekranı açılamadı: ${r.message}', "Couldn't open the installer: ${r.message}"));
  }
}
