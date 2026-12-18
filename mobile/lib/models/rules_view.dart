import 'dart:convert';
import 'dart:typed_data';

import '../services/l10n.dart';

Duration _sec(Object? v) => Duration(milliseconds: ((v as num? ?? 0) * 1000).round());
Duration? _secOrNull(Object? v) => v == null ? null : _sec(v);
List<T> _list<T>(Object? v, T Function(Map<String, dynamic>) f) =>
    v is List ? v.whereType<Map<String, dynamic>>().map(f).toList() : <T>[];

/// Haftanın günlerinde bir saat aralığı ("22:00"–"07:00" gece yarısını aşabilir).
class TimeWindowView {
  const TimeWindowView({required this.days, required this.from, required this.to});

  factory TimeWindowView.fromJson(Map<String, dynamic> j) => TimeWindowView(
        days: (j['days'] as List? ?? const []).whereType<int>().toList(),
        from: j['from'] as String? ?? '22:00',
        to: j['to'] as String? ?? '07:00',
      );

  final List<int> days;
  final String from;
  final String to;

  Map<String, Object?> toJson() => {'days': days, 'from': from, 'to': to};

  static List<String> get dayNames => [t('Pzt', 'Mon'), t('Sal', 'Tue'), t('Çar', 'Wed'), t('Per', 'Thu'), t('Cum', 'Fri'), t('Cmt', 'Sat'), t('Paz', 'Sun')];

  String get daysText {
    final d = [...days]..sort();
    if (d.length == 7) return t('Her gün', 'Every day');
    if (_eq(d, [1, 2, 3, 4, 5])) return t('Hafta içi', 'Weekdays');
    if (_eq(d, [6, 7])) return t('Hafta sonu', 'Weekends');
    return d.map((x) => dayNames[x - 1]).join(', ');
  }

  String get description => '$daysText $from–$to';

  static bool _eq(List<int> a, List<int> b) => a.length == b.length && List.generate(a.length, (i) => a[i] == b[i]).every((x) => x);
}

/// PC'nin `rules-get` (ve kural değiştiren tüm komutlar) yanıtındaki durum.
class RulesView {
  const RulesView({
    required this.date,
    required this.screenTime,
    required this.groups,
    required this.timers,
    required this.pendingRequests,
    this.sites = const [],
    this.users = const [],
    this.user,
    this.userExempt = false,
    this.userOwnRules = false,
  });

  final String date;
  final ScreenTimeView screenTime;
  final List<GroupView> groups;
  final List<TimerView> timers;
  final int pendingRequests;
  final List<SiteView> sites;

  /// Windows accounts on the computer.
  final List<UserView> users;

  /// The account this view (usage, screen time) is for; null on older PCs.
  final String? user;
  final bool userExempt;
  final bool userOwnRules;

  UserView? get currentUser {
    for (final u in users) {
      if (u.sid == user) return u;
    }
    return null;
  }

  static RulesView? tryParse(Object? data) {
    if (data is! Map<String, dynamic> || data['groups'] is! List) return null;
    try {
      return RulesView(
        date: data['date'] as String? ?? '',
        screenTime: ScreenTimeView.fromJson(data['screenTime'] as Map<String, dynamic>),
        groups: _list(data['groups'], GroupView.fromJson),
        timers: _list(data['timers'], TimerView.fromJson),
        pendingRequests: data['pendingRequests'] as int? ?? 0,
        sites: _list(data['sites'], SiteView.fromJson),
        users: _list(data['users'], UserView.fromJson),
        user: data['user'] as String?,
        userExempt: data['userExempt'] as bool? ?? false,
        userOwnRules: data['userOwnRules'] as bool? ?? false,
      );
    } catch (_) {
      return null;
    }
  }

  GroupView? group(String id) {
    for (final g in groups) {
      if (g.id == id) return g;
    }
    return null;
  }
}

class ScreenTimeView {
  const ScreenTimeView({
    required this.limitMin,
    required this.action,
    required this.enabled,
    required this.bonusMin,
    required this.used,
    required this.remaining,
    required this.bedtime,
    this.allowedHours = const [],
  });

  factory ScreenTimeView.fromJson(Map<String, dynamic> j) => ScreenTimeView(
        limitMin: j['limitMin'] as int?,
        action: j['action'] as String? ?? 'lock',
        enabled: j['enabled'] as bool? ?? false,
        bonusMin: j['bonusMin'] as int? ?? 0,
        used: _sec(j['usedSec']),
        remaining: _secOrNull(j['remainingSec']),
        bedtime: _list(j['bedtime'], TimeWindowView.fromJson),
        allowedHours: _list(j['allowedHours'], TimeWindowView.fromJson),
      );

  /// Kullanım saatleri: boş değilse bilgisayar yalnızca bu aralıklarda açık.
  final List<TimeWindowView> allowedHours;

  final int? limitMin;
  final String action;
  final bool enabled;
  final int bonusMin;
  final Duration used;
  final Duration? remaining;
  final List<TimeWindowView> bedtime;

  bool get active => enabled && limitMin != null;
}

class GroupAppView {
  const GroupAppView({required this.exe, required this.name, this.path, required this.used, this.remaining, this.blockReason});

  factory GroupAppView.fromJson(Map<String, dynamic> j) => GroupAppView(
        exe: j['exe'] as String,
        name: j['name'] as String? ?? j['exe'] as String,
        path: j['path'] as String?,
        used: _sec(j['usedSec']),
        remaining: _secOrNull(j['remainingSec']),
        blockReason: j['blockReason'] as String?,
      );

  final String exe;
  final String name;
  final String? path;
  final Duration used;
  final Duration? remaining;
  final String? blockReason;

  Map<String, Object?> toArg() => {'exe': exe, 'name': name, if (path != null) 'path': path};
}

class GroupView {
  const GroupView({
    required this.id,
    required this.name,
    required this.single,
    required this.enabled,
    required this.blocked,
    required this.limitMode,
    required this.limitMin,
    required this.bonusMin,
    required this.hasPassword,
    required this.unlocked,
    required this.used,
    required this.remaining,
    required this.schedule,
    required this.apps,
    this.users = const [],
  });

  factory GroupView.fromJson(Map<String, dynamic> j) => GroupView(
        id: j['id'] as String,
        name: j['name'] as String? ?? '',
        single: j['single'] as bool? ?? false,
        enabled: j['enabled'] as bool? ?? true,
        blocked: j['blocked'] as bool? ?? false,
        limitMode: j['limitMode'] as String? ?? 'none',
        limitMin: j['limitMin'] as int?,
        bonusMin: j['bonusMin'] as int? ?? 0,
        hasPassword: j['hasPassword'] as bool? ?? false,
        unlocked: j['unlocked'] as bool? ?? false,
        used: _sec(j['usedSec']),
        remaining: _secOrNull(j['remainingSec']),
        schedule: _list(j['schedule'], TimeWindowView.fromJson),
        apps: _list(j['apps'], GroupAppView.fromJson),
        users: (j['users'] as List? ?? const []).whereType<String>().toList(),
      );

  /// Windows accounts (SIDs) the group applies to; empty = everyone.
  final List<String> users;

  final String id;
  final String name;
  final bool single;
  final bool enabled;
  final bool blocked;

  /// none = yalnızca ölç, shared = ortak havuz, each = her uygulamaya ayrı süre.
  final String limitMode;
  final int? limitMin;
  final int bonusMin;
  final bool hasPassword;
  final bool unlocked;
  final Duration used;
  final Duration? remaining;
  final List<TimeWindowView> schedule;
  final List<GroupAppView> apps;

  bool get hasLimit => limitMode != 'none' && limitMin != null;

  /// İlk engel nedeni (varsa).
  String? get blockReason {
    for (final a in apps) {
      if (a.blockReason != null) return a.blockReason;
    }
    return null;
  }

  /// "Ortak havuz" grubunda kalan, "her uygulamaya ayrı" grupta en az kalan.
  Duration? get displayRemaining {
    if (limitMode == 'shared') return remaining;
    final r = apps.map((a) => a.remaining).whereType<Duration>().toList();
    if (r.isEmpty) return null;
    r.sort();
    return r.first;
  }
}

class TimerView {
  const TimerView({required this.id, required this.action, this.groupId, this.name, required this.due});

  factory TimerView.fromJson(Map<String, dynamic> j) => TimerView(
        id: j['id'] as String,
        action: j['action'] as String,
        groupId: j['groupId'] as String?,
        name: j['name'] as String?,
        due: DateTime.parse(j['dueUtc'] as String),
      );

  final String id;
  final String action;
  final String? groupId;
  final String? name;
  final DateTime due;

  String get description => switch (action) {
        'lock' => t('Kilitle', 'Lock'),
        'shutdown' => t('Kapat', 'Shut down'),
        'close-app' => t('${name ?? 'Uygulamayı'} kapat', 'Close ${name ?? 'the app'}'),
        _ => action,
      };
}

class ProcessView {
  const ProcessView({required this.exe, required this.name, this.path, required this.count, required this.memoryMb, required this.groupIds});

  factory ProcessView.fromJson(Map<String, dynamic> j) => ProcessView(
        exe: j['exe'] as String,
        name: j['name'] as String? ?? j['exe'] as String,
        path: j['path'] as String?,
        count: j['count'] as int? ?? 1,
        memoryMb: (j['memoryMb'] as num? ?? 0).toDouble(),
        groupIds: (j['groupIds'] as List? ?? const []).whereType<String>().toList(),
      );

  final String exe;
  final String name;
  final String? path;
  final int count;
  final double memoryMb;
  final List<String> groupIds;

  static List<ProcessView> listFrom(Object? data) => _list(data, ProcessView.fromJson);
}

class InstalledAppView {
  InstalledAppView({required this.exe, required this.name, required this.path, required this.source, String? icon})
      : icon = icon == null ? null : base64Decode(icon);

  factory InstalledAppView.fromJson(Map<String, dynamic> j) => InstalledAppView(
        exe: j['exe'] as String,
        name: j['name'] as String? ?? j['exe'] as String,
        path: j['path'] as String? ?? '',
        source: j['source'] as String? ?? '',
        icon: j['icon'] as String?,
      );

  final String exe;
  final String name;
  final String path;
  final String source;
  final Uint8List? icon;

  static List<InstalledAppView> listFrom(Object? data) => _list(data, InstalledAppView.fromJson);
}

class ActivityView {
  const ActivityView({required this.ts, required this.type, required this.text, this.detail});

  factory ActivityView.fromJson(Map<String, dynamic> j) => ActivityView(
        ts: DateTime.parse(j['ts'] as String),
        type: j['type'] as String? ?? '',
        text: j['text'] as String? ?? '',
        detail: j['detail'] as String?,
      );

  final DateTime ts;
  final String type;
  final String text;
  final String? detail;

  static List<ActivityView> listFrom(Object? data) => _list(data, ActivityView.fromJson);
}

class TimeRequestView {
  const TimeRequestView({
    this.kind = 'time',
    required this.id,
    required this.ts,
    required this.target,
    required this.targetName,
    required this.minutes,
    this.note,
    required this.status,
  });

  factory TimeRequestView.fromJson(Map<String, dynamic> j) => TimeRequestView(
        kind: j['kind'] as String? ?? 'time',
        id: j['id'] as String,
        ts: DateTime.parse(j['ts'] as String),
        target: j['target'] as String? ?? 'screen',
        targetName: j['targetName'] as String? ?? '',
        minutes: j['minutes'] as int? ?? 0,
        note: j['note'] as String?,
        status: j['status'] as String? ?? 'pending',
      );

  final String id;
  final DateTime ts;
  final String target;
  final String targetName;
  final int minutes;
  final String? note;
  final String status;

  /// time = ek süre isteği, unlock = kapı ekranından açma isteği.
  final String kind;

  bool get pending => status == 'pending';
  bool get isUnlock => kind == 'unlock';

  static List<TimeRequestView> listFrom(Object? data) => _list(data, TimeRequestView.fromJson);
}

class SettingsView {
  const SettingsView({
    required this.allowRemoteUnlock,
    required this.relockOnScreenLock,
    required this.hasParentPin,
    this.lan,
    this.tailscale,
    required this.instantDetection,
    required this.agentConnected,
    this.hasGatePassword = false,
    this.hasRecoveryCode = false,
    this.requireApprovalAtLogon = false,
    this.requireApprovalAfterRemoteShutdown = true,
    this.lockWindowsToo = true,
    this.showWidget = false,
    Map<String, dynamic> extra = const {},
  }) : _extra = extra;

  final Map<String, dynamic> _extra;

  static Map<String, (String, String)> get lockModes => {
    'input': (t('Yalnızca ekran ve giriş', 'Screen and input only'), t('Uygulamalar çalışmaya devam eder; ekran, klavye/fare ve ses engellenir.', 'Apps keep running; screen, keyboard/mouse and sound are blocked.')),
    'suspend': (t('Uygulamaları dondur', 'Pause apps'), t('Açık uygulamalar duraklatılır, kilit açılınca kaldıkları yerden devam eder.', 'Open apps are paused and pick up where they left off when unlocked.')),
    'close': (t('Uygulamaları kapat', 'Close apps'), t('Açık uygulamalar kapatılır. Kaydedilmemiş çalışmalar kaybolur.', 'Open apps are closed. Unsaved work is lost.')),
  };

  static SettingsView? tryParse(Object? data) {
    if (data is! Map<String, dynamic> || !data.containsKey('allowRemoteUnlock')) return null;
    return SettingsView(
      allowRemoteUnlock: data['allowRemoteUnlock'] as bool? ?? false,
      relockOnScreenLock: data['relockOnScreenLock'] as bool? ?? false,
      hasParentPin: data['hasParentPin'] as bool? ?? false,
      lan: data['lan'] as String?,
      tailscale: data['tailscale'] as String?,
      instantDetection: data['instantDetection'] as bool? ?? false,
      agentConnected: data['agentConnected'] as bool? ?? false,
      hasGatePassword: data['hasGatePassword'] as bool? ?? false,
      hasRecoveryCode: data['hasRecoveryCode'] as bool? ?? false,
      requireApprovalAtLogon: data['requireApprovalAtLogon'] as bool? ?? false,
      requireApprovalAfterRemoteShutdown: data['requireApprovalAfterRemoteShutdown'] as bool? ?? true,
      lockWindowsToo: data['lockWindowsToo'] as bool? ?? true,
      showWidget: data['showWidget'] as bool? ?? false,
      extra: data,
    );
  }

  /// input / suspend / close.
  String get lockMode => _extra['lockMode'] as String? ?? 'input';

  /// system / light / dark (bilgisayar pencereleri).
  String get pcTheme => _extra['theme'] as String? ?? 'system';
  String? get updateFeedUrl => _extra['updateFeedUrl'] as String?;
  bool get autoInstallUpdates => _extra['autoInstallUpdates'] as bool? ?? false;

  /// system / tr / en (computer windows).
  String get pcLanguage => _extra['language'] as String? ?? 'system';
  String? get timeZone => _extra['timeZone'] as String?;

  /// How far the Windows clock is from real time, in seconds (positive = ahead).
  double get clockSkewSec => (_extra['clockSkewSec'] as num?)?.toDouble() ?? 0;

  final bool hasGatePassword;
  final bool hasRecoveryCode;
  final bool requireApprovalAtLogon;
  final bool requireApprovalAfterRemoteShutdown;
  final bool lockWindowsToo;
  final bool showWidget;

  /// Telefona ulaşılamazsa bilgisayarı açmanın bir yolu var mı?
  bool get hasFallback => hasGatePassword || hasParentPin || hasRecoveryCode;

  final bool allowRemoteUnlock;
  final bool relockOnScreenLock;
  final bool hasParentPin;
  final String? lan;
  final String? tailscale;
  final bool instantDetection;
  final bool agentConnected;
}

/// A blocked website.
class SiteView {
  const SiteView({required this.id, required this.domain, required this.enabled, required this.always, required this.schedule, required this.blockedNow});

  factory SiteView.fromJson(Map<String, dynamic> j) => SiteView(
        id: j['id'] as String,
        domain: j['domain'] as String? ?? '',
        enabled: j['enabled'] as bool? ?? true,
        always: j['always'] as bool? ?? true,
        schedule: _list(j['schedule'], TimeWindowView.fromJson),
        blockedNow: j['blockedNow'] as bool? ?? false,
      );

  final String id;
  final String domain;
  final bool enabled;

  /// true = blocked all the time; false = only inside [schedule].
  final bool always;
  final List<TimeWindowView> schedule;
  final bool blockedNow;
}

/// A Windows account on the computer.
class UserView {
  const UserView({required this.sid, required this.name, required this.exempt, required this.ownRules, required this.current});

  factory UserView.fromJson(Map<String, dynamic> j) => UserView(
        sid: j['sid'] as String,
        name: j['name'] as String? ?? '',
        exempt: j['exempt'] as bool? ?? false,
        ownRules: j['ownRules'] as bool? ?? false,
        current: j['current'] as bool? ?? false,
      );

  final String sid;
  final String name;

  /// No rules and no sign-in approval for this account.
  final bool exempt;

  /// Has its own usage hours / daily limit.
  final bool ownRules;

  /// Signed in at the computer right now.
  final bool current;

  static List<UserView> listFrom(Object? data) => _list(data, UserView.fromJson);
}

/// Something the phone shows as a notification (from alerts-get).
class AlertItem {
  const AlertItem({required this.id, required this.kind, required this.ts, required this.text});

  factory AlertItem.fromJson(Map<String, dynamic> j) => AlertItem(
        id: j['id'] as String,
        kind: j['kind'] as String? ?? '',
        ts: DateTime.tryParse(j['ts'] as String? ?? '') ?? DateTime.now(),
        text: j['text'] as String? ?? '',
      );

  final String id;
  final String kind;
  final DateTime ts;
  final String text;

  String get title => switch (kind) {
        'unlock-request' => t('Açma isteği', 'Unlock request'),
        'time-request' => t('Ek süre isteği', 'More time requested'),
        'clock-changed' => t('Saat değiştirildi', 'Clock changed'),
        'service-gap' => t('Pock durduruldu', 'Pock was stopped'),
        'uninstall' => t('Pock kaldırılıyor', 'Pock uninstall'),
        'pair' => t('Telefon eşleştirme', 'Phone pairing'),
        'agent-restarted' => t('Pock yeniden başlatıldı', 'Pock restarted'),
        _ => t('Yanlış şifre', 'Wrong password'),
      };

  static List<AlertItem> listFrom(Object? data) => _list(data, AlertItem.fromJson);
}

/// Bilgisayar kapı ekranının durumu (hello ve gate-status).
class GateView {
  const GateView({required this.active, required this.reason, required this.message, this.exceptionUntil, this.since});

  static GateView? tryParse(Object? data) {
    if (data is! Map<String, dynamic> || !data.containsKey('active')) return null;
    return GateView(
      active: data['active'] as bool? ?? false,
      reason: data['reason'] as String? ?? 'manual',
      message: data['message'] as String? ?? '',
      exceptionUntil: data['exceptionUntil'] == null ? null : DateTime.tryParse(data['exceptionUntil'] as String),
      since: data['since'] as String?,
    );
  }

  final bool active;

  /// manual, logon, hours, bedtime, screen-time.
  final String reason;
  final String message;
  final DateTime? exceptionUntil;

  /// Kapının açıldığı an (ham metin); aynı kapı için onay sayfası iki kez açılmasın diye.
  final String? since;

  /// Süreye bağlı kapı: onay süreli izin verir.
  bool get timeBased => reason == 'hours' || reason == 'bedtime' || reason == 'screen-time';

  String get title => switch (reason) {
        'hours' => t('Kullanım saatleri dışında', 'Outside usage hours'),
        'bedtime' => t('Yatma saati', 'Bedtime'),
        'screen-time' => t('Günlük süre doldu', "Today's time is up"),
        'logon' => t('Açılışta onay bekleniyor', 'Waiting for approval at start-up'),
        _ => t('Bilgisayar kilitli', 'Computer locked'),
      };
}

/// Bilgisayarın kapı ekranındaki QR: {"t":"pc-gate","c":"...","n":"PC-ADI","h":"192.168.1.5","p":47800}
class GateQr {
  const GateQr({required this.challenge, this.machine, this.host, this.port});

  final String challenge;
  final String? machine;
  final String? host;
  final int? port;

  static GateQr? tryParse(String raw) {
    try {
      final j = jsonDecode(raw.trim());
      if (j is! Map<String, dynamic> || j['t'] != 'pc-gate' || j['c'] is! String) return null;
      return GateQr(challenge: j['c'] as String, machine: j['n'] as String?, host: j['h'] as String?, port: j['p'] as int?);
    } catch (_) {
      return null;
    }
  }
}

/// "1 sa 20 dk", "45 dk", "1 dk'dan az".
String formatDuration(Duration d) {
  if (d.inSeconds < 60) return d.inSeconds <= 0 ? t('0 dk', '0 min') : t("1 dk'dan az", 'under 1 min');
  final h = d.inHours;
  final m = d.inMinutes % 60;
  if (h == 0) return t('$m dk', '$m min');
  return m == 0 ? t('$h sa', '$h h') : t('$h sa $m dk', '$h h $m min');
}

/// "az önce", "5 dk önce", "dün 14:20" …
String formatAgo(DateTime time, [DateTime? now]) {
  now ??= DateTime.now();
  final local = time.toLocal();
  final d = now.difference(local);
  if (d.inMinutes < 1) return t('az önce', 'just now');
  if (d.inMinutes < 60) return t('${d.inMinutes} dk önce', '${d.inMinutes} min ago');
  String hm(DateTime x) => '${x.hour.toString().padLeft(2, '0')}:${x.minute.toString().padLeft(2, '0')}';
  if (local.day == now.day && d.inHours < 24) return t('bugün ${hm(local)}', 'today ${hm(local)}');
  if (d.inHours < 48) return t('dün ${hm(local)}', 'yesterday ${hm(local)}');
  return '${local.day}.${local.month}. ${hm(local)}';
}
