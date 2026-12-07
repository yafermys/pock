; Pock installer (Inno Setup 6), English and Turkish.
; build.ps1 / paketle.ps1 compiles it:  ISCC.exe /DAppVersion=3.1.0 /DStage=<staging dir> /DOutDir=<output> Pock.iss
;
; Staging dir: Pock.exe, Pock.apk, app.ico, kilit\PhoneUnlockCP.dll, kilit\punlock.exe,
;              araclar\ortak.ps1, araclar\kilitacma.ps1

#ifndef AppVersion
  #define AppVersion "3.1.0"
#endif
#ifndef Stage
  #error Stage is not defined (/DStage=...)
#endif
#ifndef OutDir
  #define OutDir "."
#endif

[Setup]
AppId={{8C1E5B9A-4F2D-4C7B-9E3A-6D5F1A2B3C4D}
AppName=Pock
AppVersion={#AppVersion}
AppVerName=Pock {#AppVersion}
AppPublisher=Pock
AppPublisherURL=https://github.com/yafermys/pock
AppSupportURL=https://github.com/yafermys/pock/issues
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=Pock Setup
DefaultDirName={autopf}\Pock
DefaultGroupName=Pock
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutDir}
OutputBaseFilename=Pock-Setup-{#AppVersion}
SetupIconFile={#Stage}\app.ico
UninstallDisplayIcon={app}\Pock.exe
UninstallDisplayName=Pock
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[CustomMessages]
en.DesktopIcon=Create a desktop shortcut
tr.DesktopIcon=Masaüstüne kısayol oluştur
en.ShortcutComment=Parental controls and remote locking from your phone
tr.ShortcutComment=Telefondan ebeveyn denetimi ve uzaktan kilitleme
en.InstallingService=Installing the Pock service...
tr.InstallingService=Pock servisi kuruluyor...
en.LaunchPock=Start Pock
tr.LaunchPock=Pock'u başlat
en.RecoveryTitle=Recovery code
tr.RecoveryTitle=Kurtarma kodu
en.RecoverySubtitle=Write this code down and keep it somewhere safe.
tr.RecoverySubtitle=Bu kodu bir kâğıda yazın ve güvenli bir yerde saklayın.
en.RecoveryText=If your phone can't be reached, type this code into the password box on the computer's lock (gate) screen to get in. It works once; you can create a new one from the Pock window or the phone. It won't be shown again.
tr.RecoveryText=Telefonunuza ulaşılamazsa, bilgisayarın kilit (kapı) ekranındaki şifre alanına bu kodu girerek bilgisayarı açabilirsiniz. Kod bir kez kullanılınca geçersiz olur; yenisi Pock penceresinden veya telefondan oluşturulur. Bu kod bir daha gösterilmez.
en.RecoveryExists=This computer already has a recovery code. You can create a new one from the Pock window.
tr.RecoveryExists=Bu bilgisayarda zaten bir kurtarma kodu var. Yenisini Pock penceresinden oluşturabilirsiniz.
en.PurgeQuestion=Also delete paired phones, rules and usage history?%n%nIf you choose No, your phones and rules pick up where they left off when Pock is installed again.
tr.PurgeQuestion=Eşleşmiş telefonlar, kurallar ve kullanım geçmişi de silinsin mi?%n%nHayır derseniz Pock yeniden kurulduğunda telefonlarınız ve kurallarınız kaldığı yerden devam eder.
en.PinTitle=Parent approval
tr.PinTitle=Ebeveyn onayı
en.PinPrompt=Pock is protected. Enter the parent PIN, the computer's unlock password or the recovery code to uninstall it:
tr.PinPrompt=Pock korumalı. Kaldırmak için ebeveyn PIN'ini, bilgisayar açma şifresini veya kurtarma kodunu girin:
en.PinWrong=That's not right. Uninstalling was cancelled.
tr.PinWrong=Yanlış. Kaldırma iptal edildi.
en.PinSilent=Pock is protected with a PIN and can't be removed silently.
tr.PinSilent=Pock PIN ile korunuyor; sessiz modda kaldırılamaz.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[InstallDelete]
; Script-based install from before 3.0
Type: filesandordirs; Name: "{autopf}\PhoneControl"

[Files]
Source: "{#Stage}\Pock.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\Pock.apk"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\kilit\*"; DestDir: "{app}\kilit"; Flags: ignoreversion
Source: "{#Stage}\araclar\*"; DestDir: "{app}\araclar"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Pock"; Filename: "{app}\Pock.exe"; Parameters: "app"; Comment: "{cm:ShortcutComment}"
Name: "{autodesktop}\Pock"; Filename: "{app}\Pock.exe"; Parameters: "app"; Tasks: desktopicon

[Run]
Filename: "{app}\Pock.exe"; Parameters: "language {language}"; Flags: runhidden waituntilterminated
Filename: "{app}\Pock.exe"; Parameters: "install"; StatusMsg: "{cm:InstallingService}"; Flags: runhidden waituntilterminated
Filename: "{app}\Pock.exe"; Parameters: "app"; Description: "{cm:LaunchPock}"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\kilit\punlock.exe"; Parameters: "unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterCP"
Filename: "{app}\kilit\punlock.exe"; Parameters: "clear"; Flags: runhidden waituntilterminated; RunOnceId: "ClearCP"
Filename: "{app}\Pock.exe"; Parameters: "uninstall {code:PurgeArg}"; Flags: runhidden waituntilterminated; RunOnceId: "UninstallService"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  RecoveryPage: TOutputMsgMemoWizardPage;
  Purge: Boolean;

procedure StopEverything;
var
  Code: Integer;
begin
  { Stop the service (old and new name) and close the helpers in the user session. }
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop PhoneControl', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Pock.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM PhoneControlService.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopEverything;
  Result := '';
end;

procedure InitializeWizard;
begin
  RecoveryPage := CreateOutputMsgMemoPage(wpInfoAfter,
    CustomMessage('RecoveryTitle'), CustomMessage('RecoverySubtitle'), CustomMessage('RecoveryText'), '');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  F: String;
  S: AnsiString;
begin
  if CurStep = ssPostInstall then
  begin
    { First install: create a recovery code (only if there isn't one) and show it. }
    F := ExpandConstant('{tmp}\recovery.txt');
    Exec(ExpandConstant('{app}\Pock.exe'), 'recovery-code --if-missing --file "' + F + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
    if (Code = 0) and LoadStringFromFile(F, S) then
    begin
      RecoveryPage.RichEditViewer.Font.Size := 18;
      RecoveryPage.RichEditViewer.Text := String(S);
      DeleteFile(F);
    end
    else
      RecoveryPage.RichEditViewer.Text := CustomMessage('RecoveryExists');
  end;
end;

{ Asks for the parent PIN in a small dialog. Returns '' when cancelled. }
function AskPin: String;
var
  Form: TSetupForm;
  Prompt: TNewStaticText;
  Edit: TPasswordEdit;
  OkButton, CancelButton: TNewButton;
begin
  Result := '';
  Form := CreateCustomForm(ScaleX(420), ScaleY(170), False, True);
  try
    Form.Caption := CustomMessage('PinTitle');
    Prompt := TNewStaticText.Create(Form);
    Prompt.Parent := Form;
    Prompt.Left := ScaleX(16);
    Prompt.Top := ScaleY(14);
    Prompt.Width := Form.ClientWidth - ScaleX(32);
    Prompt.AutoSize := False;
    Prompt.Height := ScaleY(48);
    Prompt.WordWrap := True;
    Prompt.Caption := CustomMessage('PinPrompt');
    Edit := TPasswordEdit.Create(Form);
    Edit.Parent := Form;
    Edit.Left := ScaleX(16);
    Edit.Top := ScaleY(70);
    Edit.Width := Form.ClientWidth - ScaleX(32);
    OkButton := TNewButton.Create(Form);
    OkButton.Parent := Form;
    OkButton.Caption := SetupMessage(msgButtonOK);
    OkButton.Left := Form.ClientWidth - ScaleX(200);
    OkButton.Top := ScaleY(118);
    OkButton.Width := ScaleX(88);
    OkButton.ModalResult := mrOk;
    OkButton.Default := True;
    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Caption := SetupMessage(msgButtonCancel);
    CancelButton.Left := Form.ClientWidth - ScaleX(104);
    CancelButton.Top := ScaleY(118);
    CancelButton.Width := ScaleX(88);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;
    Form.ActiveControl := Edit;
    if Form.ShowModal = mrOk then Result := Trim(Edit.Text);
  finally
    Form.Free;
  end;
end;

function InitializeUninstall: Boolean;
var
  Code: Integer;
  Pin: String;
begin
  Result := True;
  { Once a phone is paired and a PIN exists, uninstalling needs the PIN. 0 = ok, 2 = PIN needed, 3 = wrong. }
  if Exec(ExpandConstant('{app}\Pock.exe'), 'uninstall-check', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 2) then
  begin
    if UninstallSilent then
    begin
      Log(CustomMessage('PinSilent'));
      Result := False;
      Exit;
    end;
    Pin := AskPin;
    if Pin = '' then
    begin
      Result := False;
      Exit;
    end;
    Exec(ExpandConstant('{app}\Pock.exe'), 'uninstall-check --pin "' + Pin + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
    if Code <> 0 then
    begin
      MsgBox(CustomMessage('PinWrong'), mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
  Purge := MsgBox(CustomMessage('PurgeQuestion'), mbConfirmation, MB_YESNO) = IDYES;
end;

function PurgeArg(Param: String): String;
begin
  if Purge then Result := '--purge' else Result := '';
end;