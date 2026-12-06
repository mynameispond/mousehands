#ifndef SourceDir
  #error Set SourceDir to the published x64 application directory.
#endif
#ifndef OutputDir
  #error Set OutputDir to the installer output directory.
#endif
#ifndef AppVersion
  #define AppVersion "1.0.7"
#endif

#define PayloadManifestName "mousehands-payload.txt"
#define PayloadManifest AddBackslash(SourceDir) + PayloadManifestName
#define SetupIcon AddBackslash(SourceDir) + "MouseHands.ico"
#ifdef TestLegacyNoManifest
  #ifndef TestId
    #error TestLegacyNoManifest is only allowed for an isolated test identity.
  #endif
#else
  #if !FileExists(PayloadManifest)
    #error The published application is missing mousehands-payload.txt.
  #endif
  #define PayloadManifestHash GetSHA256OfFile(PayloadManifest)
#endif
#ifdef LegacyManifest
  #if !FileExists(LegacyManifest)
    #error The supplied legacy payload manifest does not exist.
  #endif
#endif

#define AppExe "MouseHands.exe"
#define PayloadExe AddBackslash(SourceDir) + AppExe
#if !FileExists(PayloadExe)
  #error The published application is missing MouseHands.exe.
#endif
#if GetVersionNumbersString(PayloadExe) != AppVersion + ".0"
  #error AppVersion must match the first three parts of MouseHands.exe FileVersion, with a fourth part of zero.
#endif

#ifdef TestId
  #define AppName "MouseHands-Test-" + TestId
  #define AppIdentity AppName
  #define StartupValue AppName
#else
  #define AppName "MouseHands"
  #define AppIdentity "7429FAE1-EC9A-470B-8DA8-2518DE09606A"
  #define StartupValue "MouseHands"
#endif
#define AppPath "{localappdata}\Programs\" + AppName

[Setup]
AppId={#AppIdentity}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
DefaultDirName={#AppPath}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupMutex=Local\{#AppName}Setup
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#AppExe}
OutputDir={#OutputDir}
OutputBaseFilename=MouseHands-Setup-{#AppVersion}-x64
Compression=lzma2
SolidCompression=yes
#if FileExists(SetupIcon)
SetupIconFile={#SetupIcon}
#endif

[Files]
#ifndef TestLegacyNoManifest
Source: "{#PayloadManifest}"; Flags: dontcopy
#endif
#ifdef LegacyManifest
Source: "{#LegacyManifest}"; DestName: "mousehands-legacy.txt"; Flags: dontcopy
#endif
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppIdentity}_is1';
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunningMutex = 'Local\{#AppName}';

function InstalledVersion: Int64;
var
  Major, Minor, Patch, Revision: Word;
  VersionText: String;
  RegisteredVersion: Int64;
begin
  Result := 0;
  if GetVersionComponents(ExpandConstant('{#AppPath}\{#AppExe}'),
      Major, Minor, Patch, Revision) then
    Result := PackVersionComponents(Major, Minor, Patch, 0);

  if RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', VersionText) then begin
    if StrToVersion(VersionText, RegisteredVersion) then begin
      if ComparePackedVersion(RegisteredVersion, Result) > 0 then
        Result := RegisteredVersion;
    end;
  end;
end;

function InitializeSetup: Boolean;
var
  CurrentVersion, TargetVersion: Int64;
  Major, Minor, Patch, Revision: Word;
  MessageText: String;
begin
  CurrentVersion := InstalledVersion;
  StrToVersion('{#AppVersion}', TargetVersion);
  Result := ComparePackedVersion(CurrentVersion, TargetVersion) <= 0;
  if Result then
    Exit;

  UnpackVersionComponents(CurrentVersion, Major, Minor, Patch, Revision);
  MessageText := Format('{#AppName} %d.%d.%d is installed. Install the older version {#AppVersion}?', [Major, Minor, Patch]);

  if WizardSilent then
    Log('Silent downgrade blocked. ' + MessageText)
  else
    Result := MsgBox(MessageText, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;


#ifndef TestLegacyNoManifest
const
  PayloadManifestName = '{#PayloadManifestName}';
  LegacyManifestName = 'mousehands-legacy.txt';
  ReadFileAccess = $80000000;
  WriteFileAccess = $40000000;
  CreateNew = 1;
  InventoryKey = 'Software\{#AppName}\Installer';
  DeleteFileAccess = $10000;
  ShareRead = 1;
  OpenExisting = 3;
  OpenReparsePoint = $200000;
  BackupSemantics = $2000000;
  FileAttributeTagInfo = 9;
  FileDispositionInfo = 4;

type
  THandleArray = array of THandle;
  TFileAttributeTagInfo = record
    Attributes: DWORD;
    Tag: DWORD;
  end;

var
  PreviousManifest: TArrayOfString;
  InventoryCaptured: Boolean;

function OpenPath(Name: String; Access, Share: DWORD; Security: NativeUInt;
  Creation, Flags: DWORD; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function FileAttributes(Handle: THandle; InfoClass: Integer;
  var Info: TFileAttributeTagInfo; Size: DWORD): BOOL;
  external 'GetFileInformationByHandleEx@kernel32.dll stdcall';
function MarkFileForDeletion(Handle: THandle; InfoClass: Integer;
  var DeletePending: Byte; Size: DWORD): BOOL;
  external 'SetFileInformationByHandle@kernel32.dll stdcall';
function ClosePath(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';
function FlushPath(Handle: THandle): BOOL;
  external 'FlushFileBuffers@kernel32.dll stdcall';

function OpenPlainPath(const Path, ExpectedName: String; Access: DWORD; Directory: Boolean): THandle;
var
  Info: TFileAttributeTagInfo;
  Entry: TFindRec;
  Valid: Boolean;
begin
  Result := OpenPath(PathConvertNormalToSuper(Path), Access, ShareRead, 0,
    OpenExisting, OpenReparsePoint or BackupSemantics, 0);
  if Result = THandle(-1) then
    Exit;

  Valid := FileAttributes(Result, FileAttributeTagInfo, Info, 8);
  if Valid then begin
    Valid := ((Info.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) = Directory;
    Valid := Valid and ((Info.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) = 0);
  end;

  // Require the actual name so an 8.3 alias cannot bypass the new inventory.
  if Valid and (ExpectedName <> '') then begin
    Valid := FindFirst(Path, Entry);
    if Valid then begin
      Valid := CompareText(Entry.Name, ExpectedName) = 0;
      FindClose(Entry);
    end;
  end;

  if not Valid then begin
    ClosePath(Result);
    Result := THandle(-1);
  end;
end;

function ValidRelativePath(const Path: String): Boolean;
var
  I, Start: Integer;
  C, Last: Char;
begin
  Result := False;
  if (Path = '') or (Length(Path) > 1024) or (CompareText(Path, PayloadManifestName) = 0) then
    Exit;

  Start := 1;
  Last := #0;
  if (Pos('\', Path) = 0) and (Pos('unins', Lowercase(Path)) = 1) then
    Exit;
  // Treat the end of the string as a separator to validate the final component.
  for I := 1 to Length(Path) + 1 do begin
    C := '\';
    if I <= Length(Path) then
      C := Path[I];
    if C = '\' then begin
      if (I = Start) or (I - Start > 255) or (Last = '.') or (Last = ' ') then
        Exit;
      Start := I + 1;
    end else if (Ord(C) < 32) or (Ord(C) > 126) or (Pos(C, ':/<>?"|*') > 0) then
      Exit;
    Last := C;
  end;
  Result := True;
end;

function ParseManifestLine(const Line: String; var Digest, Path: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if Length(Line) < 66 then
    Exit;
  if Line[65] <> #9 then
    Exit;
  Digest := Lowercase(Copy(Line, 1, 64));
  for I := 1 to 64 do begin
    if Pos(Digest[I], '0123456789abcdef') = 0 then
      Exit;
  end;
  Path := Copy(Line, 66, Length(Line));
  Result := ValidRelativePath(Path);
end;

function IsLegacyVersion: Boolean;
var
  CurrentVersion: Int64;
  Major, Minor, Patch, Build: Word;
begin
  if GetVersionComponents(ExpandConstant('{#AppPath}\{#AppExe}'), Major, Minor, Patch, Build) then
    CurrentVersion := PackVersionComponents(Major, Minor, Patch, 0)
  else
    CurrentVersion := InstalledVersion;
  Result := SamePackedVersion(CurrentVersion, PackVersionComponents(1, 0, 0, 0))
    or SamePackedVersion(CurrentVersion, PackVersionComponents(1, 0, 1, 0));
end;

procedure AddInventoryLines(const Lines: TArrayOfString; Inventory: TStringList);
var
  I: Integer;
  Digest, Path: String;
begin
  for I := 0 to GetArrayLength(Lines) - 1 do begin
    if ParseManifestLine(Lines[I], Digest, Path) then
      Inventory.Add(Digest + #9 + Path);
  end;
end;

function NewInventory: TStringList;
begin
  Result := TStringList.Create;
  Result.CaseSensitive := False;
  Result.Sorted := True;
  Result.Duplicates := dupIgnore;
end;

procedure ReadInstalledManifest(const Root: String; Inventory: TStringList; RequireCurrent: Boolean);
var
  Manifest: String;
  Handle: THandle;
  Entry: TFindRec;
  Lines: TArrayOfString;
begin
  Manifest := AddBackslash(Root) + PayloadManifestName;
  if not FindFirst(Manifest, Entry) then begin
    if RequireCurrent then
      RaiseException('The MouseHands payload manifest is missing. Reinstall MouseHands to restore it, then try uninstalling again.');
    Exit;
  end;
  FindClose(Entry);
  Handle := OpenPlainPath(Manifest, PayloadManifestName, ReadFileAccess, False);
  if Handle = THandle(-1) then
    RaiseException('The installed MouseHands payload manifest could not be opened safely.');
  try
    if RequireCurrent and (CompareText(GetSHA256OfFile(Manifest), '{#PayloadManifestHash}') <> 0) then
      RaiseException('The MouseHands payload manifest changed. Reinstall MouseHands to restore it, then try uninstalling again.');
    if not LoadStringsFromFile(Manifest, Lines) then
      RaiseException('The installed MouseHands payload manifest could not be read.');
    AddInventoryLines(Lines, Inventory);
  finally
    ClosePath(Handle);
  end;
end;

procedure ReadRetiredInventory(Inventory: TStringList);
var
  Saved, Digest, Path: String;
  Lines: TStringList;
  I: Integer;
begin
  if not RegQueryStringValue(HKCU, InventoryKey, 'RetiredPayload', Saved) then
    Exit;
  Lines := TStringList.Create;
  try
    Lines.Text := Saved;
    for I := 0 to Lines.Count - 1 do begin
      if ParseManifestLine(Lines[I], Digest, Path) then
        Inventory.Add(Digest + #9 + Path);
    end;
  finally
    Lines.Free;
  end;
end;

procedure SaveRetiredInventory(Inventory: TStringList);
begin
  if Inventory.Count > 0 then begin
    if not RegWriteStringValue(HKCU, InventoryKey, 'RetiredPayload', Inventory.Text) then
      RaiseException('The MouseHands retired-file inventory could not be saved.');
  end else if RegValueExists(HKCU, InventoryKey, 'RetiredPayload') then begin
    if not RegDeleteValue(HKCU, InventoryKey, 'RetiredPayload') then
      RaiseException('The MouseHands retired-file inventory could not be cleared.');
    RegDeleteKeyIfEmpty(HKCU, InventoryKey);
  end;
end;

procedure ReadKnownInventory(const Root: String; Inventory: TStringList);
var
  Lines: TArrayOfString;
begin
  ReadRetiredInventory(Inventory);
  ReadInstalledManifest(Root, Inventory, False);
#ifdef LegacyManifest
  if IsLegacyVersion then begin
    ExtractTemporaryFile(LegacyManifestName);
    if not LoadStringsFromFile(ExpandConstant('{tmp}\') + LegacyManifestName, Lines) then
      RaiseException('The legacy MouseHands payload manifest could not be read.');
    AddInventoryLines(Lines, Inventory);
  end;
#endif
end;

function PathPresent(const Path: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := FindFirst(Path, Entry);
  if Result then
    FindClose(Entry);
end;

procedure CloseOwnedFolders(var Folders: THandleArray);
var
  I: Integer;
begin
  for I := GetArrayLength(Folders) - 1 downto 0 do begin
    if (Folders[I] <> 0) and (Folders[I] <> THandle(-1)) then
      ClosePath(Folders[I]);
  end;
end;

function OpenOwnedFile(const Root, Path: String; Access: DWORD; var Folders: THandleArray;
  var Missing: Boolean): THandle;
var
  Split, Count: Integer;
  Parent, Rest, Component: String;
  Handle: THandle;
begin
  Result := THandle(-1);
  Parent := Root;
  Rest := Path;
  Split := Pos('\', Rest);
  while Split > 0 do begin
    Component := Copy(Rest, 1, Split - 1);
    Parent := AddBackslash(Parent) + Component;
    Handle := OpenPlainPath(Parent, Component, ReadFileAccess, True);
    if Handle = THandle(-1) then begin
      Missing := not PathPresent(Parent);
      Exit;
    end;
    Count := GetArrayLength(Folders);
    SetArrayLength(Folders, Count + 1);
    Folders[Count] := Handle;
    Rest := Copy(Rest, Split + 1, Length(Rest));
    Split := Pos('\', Rest);
  end;
  Parent := AddBackslash(Parent) + Rest;
  Result := OpenPlainPath(Parent, Rest, Access, False);
  Missing := (Result = THandle(-1)) and not PathPresent(Parent);
end;

function DeleteRetiredFile(const Root, Path, Digest: String): Boolean;
var
  Handle: THandle;
  Folders: THandleArray;
  Stream: THandleStream;
  DeletePending: Byte;
  Missing: Boolean;
begin
  Result := False;
  try
    Handle := OpenOwnedFile(Root, Path, ReadFileAccess or DeleteFileAccess, Folders, Missing);
    if Handle = THandle(-1) then begin
      Result := Missing;
      Exit;
    end;
    try
      Stream := THandleStream.Create(Handle);
      try
        if CompareText(GetSHA256OfStream(Stream), Digest) = 0 then begin
          DeletePending := 1;
          Result := MarkFileForDeletion(Handle, FileDispositionInfo, DeletePending, 1);
        end;
      finally
        Stream.Free;
      end;
    finally
      ClosePath(Handle);
    end;
  finally
    CloseOwnedFolders(Folders);
  end;
end;

procedure RemoveObsoletePayload;
var
  Root, Digest, Path: String;
  RootHandle: THandle;
  I: Integer;
  Deferred: TStringList;
  Resolved: Boolean;
begin
  if not InventoryCaptured then
    Exit;
  if GetArrayLength(PreviousManifest) = 0 then begin
    Deferred := NewInventory;
    try
      SaveRetiredInventory(Deferred);
    finally
      Deferred.Free;
    end;
    Exit;
  end;
  Root := ExpandConstant('{#AppPath}');
  RootHandle := OpenPlainPath(Root, '', ReadFileAccess, True);
  if RootHandle = THandle(-1) then
    Exit;
  Deferred := NewInventory;
  try
    for I := 0 to GetArrayLength(PreviousManifest) - 1 do begin
      if ParseManifestLine(PreviousManifest[I], Digest, Path) then begin
        Resolved := False;
        try
          Resolved := DeleteRetiredFile(Root, Path, Digest);
        except
          Log('Could not check previously installed MouseHands payload file: ' + Path);
        end;
        if not Resolved then
          Deferred.Add(PreviousManifest[I]);
      end;
    end;
    SaveRetiredInventory(Deferred);
  finally
    Deferred.Free;
    ClosePath(RootHandle);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    try
      RemoveObsoletePayload;
    except
      Log('Could not clean up obsolete MouseHands payload files: ' + GetExceptionMessage);
    end;
  end;
end;

procedure SaveRecoveredFile(Source: THandleStream; const Destination: String);
var
  Handle: THandle;
  Target: THandleStream;
  Size: Int64;
  DeletePending: Byte;
begin
  Handle := OpenPath(PathConvertNormalToSuper(Destination), WriteFileAccess or DeleteFileAccess,
    0, 0, CreateNew, OpenReparsePoint, 0);
  if Handle = THandle(-1) then
    RaiseException('Could not create a MouseHands recovery copy.');
  try
    try
      Target := THandleStream.Create(Handle);
      try
        Size := Source.Seek(0, soFromEnd);
        Source.Seek(0, soFromBeginning);
        if Size > 0 then begin
          if Target.CopyFrom(Source, Size, 65536) <> Size then
            RaiseException('Could not write the complete MouseHands recovery copy.');
        end;
        if not FlushPath(Handle) then
          RaiseException('Could not flush the MouseHands recovery copy.');
      finally
        Target.Free;
      end;
    except
      DeletePending := 1;
      MarkFileForDeletion(Handle, FileDispositionInfo, DeletePending, 1);
      RaiseException(GetExceptionMessage);
    end;
  finally
    ClosePath(Handle);
  end;
end;

function OpenRecoveryDirectory(const Parent, Name: String): THandle;
var
  Path: String;
begin
  Path := AddBackslash(Parent) + Name;
  if not PathPresent(Path) then
    CreateDir(Path);
  Result := OpenPlainPath(Path, Name, ReadFileAccess, True);
  if Result = THandle(-1) then
    RaiseException('The MouseHands recovery directory could not be opened safely.');
end;

procedure CreateRecoverySession(var RecoveryFolder: String; var Folders: THandleArray);
var
  SettingsRoot, RecoveryRoot, FolderName: String;
begin
  SettingsRoot := ExpandConstant('{localappdata}\{#AppName}');
  RecoveryRoot := AddBackslash(SettingsRoot) + 'RecoveredFiles';
  FolderName := GetDateTimeString('yyyymmdd-hhnnss-zzz', #0, #0);
  RecoveryFolder := AddBackslash(RecoveryRoot) + FolderName;
  SetArrayLength(Folders, 1);
  Folders[0] := OpenRecoveryDirectory(ExpandConstant('{localappdata}'), '{#AppName}');
  SetArrayLength(Folders, 2);
  Folders[1] := OpenRecoveryDirectory(SettingsRoot, 'RecoveredFiles');
  if not CreateDir(RecoveryFolder) then
    RaiseException('Could not create a unique MouseHands recovery folder.');
  SetArrayLength(Folders, 3);
  Folders[2] := OpenPlainPath(RecoveryFolder, FolderName, ReadFileAccess, True);
  if Folders[2] = THandle(-1) then
    RaiseException('The MouseHands recovery folder could not be opened safely.');
end;

procedure RecoverFile(Source: THandleStream; const Root, Path: String);
var
  Parent, Rest, Component: String;
  Folders: THandleArray;
  Count, Split: Integer;
  Handle: THandle;
begin
  Parent := Root;
  Rest := Path;
  Split := Pos('\', Rest);
  try
    while Split > 0 do begin
      Component := Copy(Rest, 1, Split - 1);
      Handle := OpenRecoveryDirectory(Parent, Component);
      Count := GetArrayLength(Folders);
      SetArrayLength(Folders, Count + 1);
      Folders[Count] := Handle;
      Parent := AddBackslash(Parent) + Component;
      Rest := Copy(Rest, Split + 1, Length(Rest));
      Split := Pos('\', Rest);
    end;
    SaveRecoveredFile(Source, AddBackslash(Parent) + Rest);
  finally
    CloseOwnedFolders(Folders);
  end;
end;

procedure SaveModifiedFile(const Root, Path: String; Known: TStringList;
  var RecoveryFolder: String; var RecoveryFolders: THandleArray);
var
  Handle: THandle;
  Folders: THandleArray;
  Missing: Boolean;
  Stream: THandleStream;
  Digest: String;
begin
  try
    Handle := OpenOwnedFile(Root, Path, ReadFileAccess, Folders, Missing);
    if Handle = THandle(-1) then begin
      if not Missing then
        RaiseException('Could not read this installed MouseHands file safely: ' + Path);
      Exit;
    end;
    try
      Stream := THandleStream.Create(Handle);
      try
        Digest := GetSHA256OfStream(Stream);
        if Known.IndexOf(Digest + #9 + Path) >= 0 then
          Exit;
        if RecoveryFolder = '' then
          CreateRecoverySession(RecoveryFolder, RecoveryFolders);
        RecoverFile(Stream, RecoveryFolder, Path);
        Log('Recovered modified MouseHands file ' + Path + ' to ' + RecoveryFolder);
      finally
        Stream.Free;
      end;
    finally
      ClosePath(Handle);
    end;
  finally
    CloseOwnedFolders(Folders);
  end;
end;

procedure ProtectFiles(const Root: String; Paths, Known: TStringList);
var
  RecoveryFolder: String;
  RecoveryFolders: THandleArray;
  I: Integer;
begin
  try
    for I := 0 to Paths.Count - 1 do
      SaveModifiedFile(Root, Paths[I], Known, RecoveryFolder, RecoveryFolders);
  finally
    CloseOwnedFolders(RecoveryFolders);
  end;
end;

procedure ProtectFilesBeforeReplacement(const Root: String; Paths, Previous: TStringList;
  const Incoming: TArrayOfString);
var
  Recognized: TStringList;
begin
  Recognized := NewInventory;
  try
    Recognized.AddStrings(Previous);
    AddInventoryLines(Incoming, Recognized);
    ProtectFiles(Root, Paths, Recognized);
  finally
    Recognized.Free;
  end;
end;

procedure CapturePreviousManifest;
var
  Root, Digest, Path: String;
  RootHandle: THandle;
  Known, Current: TStringList;
  Lines: TArrayOfString;
  I: Integer;
begin
  InventoryCaptured := False;
  SetArrayLength(PreviousManifest, 0);
  Root := ExpandConstant('{#AppPath}');
  RootHandle := OpenPlainPath(Root, '', ReadFileAccess, True);
  if RootHandle = THandle(-1) then begin
    if DirExists(Root) then
      RaiseException('The existing MouseHands application directory could not be opened safely.');
    Exit;
  end;
  Known := NewInventory;
  Current := NewInventory;
  try
    ReadKnownInventory(Root, Known);
    ExtractTemporaryFile(PayloadManifestName);
    if not LoadStringsFromFile(ExpandConstant('{tmp}\') + PayloadManifestName, Lines) then
      RaiseException('The new MouseHands payload manifest could not be read.');
    if GetArrayLength(Lines) = 0 then
      RaiseException('The new MouseHands payload manifest is empty.');
    for I := 0 to GetArrayLength(Lines) - 1 do begin
      if not ParseManifestLine(Lines[I], Digest, Path) then
        RaiseException('The new MouseHands payload manifest is invalid.');
      Current.Add(Path);
    end;
    ProtectFilesBeforeReplacement(Root, Current, Known, Lines);
    // Persist all prior hashes until the new payload has copied successfully.
    SaveRetiredInventory(Known);
    InventoryCaptured := True;
    for I := Known.Count - 1 downto 0 do begin
      Path := Copy(Known[I], 66, Length(Known[I]));
      if Current.IndexOf(Path) >= 0 then
        Known.Delete(I);
    end;

    SetArrayLength(PreviousManifest, Known.Count);
    for I := 0 to Known.Count - 1 do
      PreviousManifest[I] := Known[I];
  finally
    Current.Free;
    Known.Free;
    ClosePath(RootHandle);
  end;
end;

procedure ProtectModifiedPayload;
var
  Root: String;
  RootHandle: THandle;
  Known, Paths: TStringList;
  I: Integer;
begin
  Root := ExpandConstant('{#AppPath}');
  RootHandle := OpenPlainPath(Root, '', ReadFileAccess, True);
  if RootHandle = THandle(-1) then
    RaiseException('The MouseHands application directory could not be opened safely.');
  Known := NewInventory;
  Paths := NewInventory;
  try
    ReadRetiredInventory(Known);
    ReadInstalledManifest(Root, Known, True);
    for I := 0 to Known.Count - 1 do
      Paths.Add(Copy(Known[I], 66, Length(Known[I])));
    ProtectFiles(Root, Paths, Known);
  finally
    Paths.Free;
    Known.Free;
    ClosePath(RootHandle);
  end;
end;

#endif

function CloseRunningMouseHands: Boolean;
var
  Executable: String;
  ExitCode, Attempt: Integer;
begin
  Result := not CheckForMutexes(RunningMutex);
  if Result then
    Exit;
  Executable := ExpandConstant('{#AppPath}\{#AppExe}');
  if FileExists(Executable) then
    Exec(Executable, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ExitCode);
  for Attempt := 1 to 30 do begin
    Result := not CheckForMutexes(RunningMutex);
    if Result then
      Exit;
    Sleep(100);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if CompareText(RemoveBackslashUnlessRoot(WizardDirValue), ExpandConstant('{#AppPath}')) <> 0 then
    Result := '{#AppName} must be installed in ' + ExpandConstant('{#AppPath}') + '.'
  else if not CloseRunningMouseHands then
    Result := 'Exit {#AppName} from its notification area menu, then try again.';
#ifndef TestLegacyNoManifest
  if Result = '' then begin
    try
      CapturePreviousManifest;
    except
      Result := GetExceptionMessage;
      Log(Result);
    end;
  end;
#endif
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseRunningMouseHands;
  if not Result then
    SuppressibleMsgBox('Exit {#AppName} from its notification area menu, then try again.',
      mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppExePath, Command: String;
begin
#ifndef TestLegacyNoManifest
  if CurUninstallStep = usUninstall then begin
    try
      ProtectModifiedPayload;
    except
      SuppressibleMsgBox('MouseHands could not safely recover modified files. Uninstall stopped. ' +
        GetExceptionMessage, mbError, MB_OK, IDOK);
      Abort;
    end;
  end;
  if CurUninstallStep = usPostUninstall then begin
    RegDeleteValue(HKCU, InventoryKey, 'RetiredPayload');
    RegDeleteKeyIfEmpty(HKCU, InventoryKey);
  end;
#endif
  if CurUninstallStep <> usPostUninstall then
    Exit;
  if not RegQueryStringValue(HKCU, StartupKey, '{#StartupValue}', Command) then
    Exit;

  AppExePath := '"' + ExpandConstant('{app}\{#AppExe}') + '"';
  if CompareText(Trim(Command), AppExePath + ' --background') = 0 then begin
    if not RegDeleteValue(HKCU, StartupKey, '{#StartupValue}') then
      Log('Could not remove the {#AppName} startup entry.');
  end;
end;
