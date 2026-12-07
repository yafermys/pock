import 'dart:convert';

import 'package:cryptography/cryptography.dart';

/// Protokol v2 içerik şifrelemesi (PC tarafı: service/Crypto.cs).
///
/// Şifreleme anahtarı eşleşme anahtarından HKDF-SHA256 ile türetilir. İçerik AES-256-GCM ile
/// şifrelenir; isteğin nonce'u ek doğrulanan veri (AAD) olarak bağlanır.
class Envelope {
  static final _hkdf = Hkdf(hmac: Hmac.sha256(), outputLength: 32);
  static final _aes = AesGcm.with256bits();
  static final _info = utf8.encode('pc-kontrol enc v1');
  static const _tagSize = 16;

  static Future<SecretKey> deriveEncKey(List<int> pairingKey) =>
      _hkdf.deriveKey(secretKey: SecretKey(pairingKey), nonce: const [], info: _info);

  /// (iv, şifreli metin + etiket), ikisi de base64.
  static Future<(String, String)> encrypt(SecretKey key, List<int> plain, String aad) async {
    final box = await _aes.encrypt(plain, secretKey: key, nonce: _aes.newNonce(), aad: utf8.encode(aad));
    return (base64Encode(box.nonce), base64Encode([...box.cipherText, ...box.mac.bytes]));
  }

  /// Açık metin veya doğrulama başarısızsa null.
  static Future<List<int>?> decrypt(SecretKey key, String? iv, String? payload, String aad) async {
    if (iv == null || payload == null) return null;
    try {
      final all = base64Decode(payload);
      if (all.length < _tagSize) return null;
      final box = SecretBox(
        all.sublist(0, all.length - _tagSize),
        nonce: base64Decode(iv),
        mac: Mac(all.sublist(all.length - _tagSize)),
      );
      return await _aes.decrypt(box, secretKey: key, aad: utf8.encode(aad));
    } catch (_) {
      return null;
    }
  }
}
