; ZG MCP — Per-user Inno Setup 6 installer (Revit 2022–2027 + stdio shim + AI app auto-connect)
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{B4A1E7F2-9C4D-42A1-8E65-3F1D8C2B7E90}
AppName=ZG MCP
AppVersion={#AppVersion}
AppVerName=ZG MCP {#AppVersion}
AppPublisher=Ziad Gamal
AppPublisherURL=https://github.com/ziadgamal1/ZG-MCP
DefaultDirName={localappdata}\ZG-MCP
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
LicenseFile=..\..\LICENSE
OutputDir=output
OutputBaseFilename=ZG-MCP-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=ZG MCP {#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
; Stdio shim (always installed to %LOCALAPPDATA%\ZG-MCP\bin)
Source: "..\..\src\ZG.Mcp.Shim\bin\Release\net8.0\*"; DestDir: "{localappdata}\ZG-MCP\bin"; Flags: ignoreversion recursesubdirs createallsubdirs

; Default ISO 19650 standards file (preserved if customized by user)
Source: "..\..\standards\iso19650.json"; DestDir: "{localappdata}\ZG-MCP\standards"; Flags: onlyifdoesntexist

; Revit 2022
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R22\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2022\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2022')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R22\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2022\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2022')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R22\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2022\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2022')

; Revit 2023
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R23\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2023\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2023')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R23\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2023\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2023')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R23\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2023\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2023')

; Revit 2024
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R24\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2024\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2024')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R24\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2024\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2024')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R24\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2024\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2024')

; Revit 2025
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R25\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2025\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2025')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R25\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2025\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2025')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R25\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2025\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2025')

; Revit 2026
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R26\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2026\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2026')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R26\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2026\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2026')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R26\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2026\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2026')

; Revit 2027
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R27\*.dll"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2027\ZG.Mcp"; Flags: ignoreversion; Check: IsRevitYearSelected('2027')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R27\*.pdb"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2027\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2027')
Source: "..\..\src\ZG.Mcp.Revit\bin\Release R27\*.json"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2027\ZG.Mcp"; Flags: ignoreversion skipifsourcedoesntexist; Check: IsRevitYearSelected('2027')

[UninstallDelete]
; Remove all installed Revit add-in folders and .addin manifests
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2022\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2022\ZG.Mcp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2023\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2023\ZG.Mcp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2024\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2024\ZG.Mcp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2025\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2025\ZG.Mcp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2026\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2026\ZG.Mcp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2027\ZG.Mcp.addin"
Type: filesandordirs; Name: "{userappdata}\Autodesk\Revit\Addins\2027\ZG.Mcp"

; Remove shim binaries and session directory
Type: filesandordirs; Name: "{localappdata}\ZG-MCP\bin"
Type: filesandordirs; Name: "{localappdata}\ZG-MCP\sessions"

[Code]
var
  RevitYearsPage: TInputOptionWizardPage;
  RevitYears: array[0..5] of String;
  AiAppsPage: TInputOptionWizardPage;
  AiAppIds: array[0..9] of String;
  AiAppNames: array[0..9] of String;

function IsRevitRunning(): Boolean;
var
  WbemLocator, WbemServices, ProcessSet: Variant;
begin
  Result := False;
  try
    WbemLocator := CreateOleObject('WbemScripting.SWbemLocator');
    WbemServices := WbemLocator.ConnectServer('.', 'root\CIMV2');
    ProcessSet := WbemServices.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''Revit.exe''');
    Result := ProcessSet.Count > 0;
  except
    Result := False;
  end;
end;

function HasClaudeMsixPackage(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{localappdata}\Packages\Claude_*'), FindRec) then
  begin
    try
      Result := (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0;
    finally
      FindClose(FindRec);
    end;
  end;
end;

function DetectAiApp(AppId: String): Boolean;
var
  UserProfile, AppData, LocalAppData, HermesHome: String;
begin
  UserProfile := GetEnv('USERPROFILE');
  AppData := ExpandConstant('{userappdata}');
  LocalAppData := ExpandConstant('{localappdata}');
  HermesHome := GetEnv('HERMES_HOME');
  Result := False;

  if AppId = 'claude-desktop' then
    Result := DirExists(AppData + '\Claude') or HasClaudeMsixPackage() or
              FileExists(LocalAppData + '\AnthropicClaude\claude.exe') or
              FileExists(LocalAppData + '\Programs\claude\Claude.exe')
  else if AppId = 'claude-code' then
    Result := FileExists(UserProfile + '\.claude.json') or DirExists(UserProfile + '\.claude') or
              FileExists(UserProfile + '\.local\bin\claude.exe') or FileExists(AppData + '\npm\claude.cmd')
  else if AppId = 'antigravity' then
    Result := FileExists(UserProfile + '\.gemini\config\mcp_config.json') or
              DirExists(UserProfile + '\.gemini\config') or
              FileExists(LocalAppData + '\agy\bin\agy.exe')
  else if AppId = 'antigravity-ide' then
    Result := FileExists(UserProfile + '\.gemini\antigravity\mcp_config.json') or
              DirExists(UserProfile + '\.gemini\antigravity') or
              FileExists(LocalAppData + '\Programs\antigravity\Antigravity.exe')
  else if AppId = 'gemini-cli' then
    Result := FileExists(UserProfile + '\.gemini\settings.json') or FileExists(AppData + '\npm\gemini.cmd')
  else if AppId = 'cursor' then
    Result := DirExists(UserProfile + '\.cursor') or FileExists(LocalAppData + '\Programs\cursor\Cursor.exe')
  else if AppId = 'windsurf' then
    Result := DirExists(UserProfile + '\.codeium\windsurf') or FileExists(LocalAppData + '\Programs\windsurf\Windsurf.exe')
  else if AppId = 'vscode' then
    Result := DirExists(AppData + '\Code\User') or
              FileExists(LocalAppData + '\Programs\Microsoft VS Code\Code.exe') or
              FileExists(ExpandConstant('{commonpf}\Microsoft VS Code\Code.exe'))
  else if AppId = 'codex' then
    Result := DirExists(UserProfile + '\.codex') or FileExists(AppData + '\npm\codex.cmd')
  else if AppId = 'hermes' then
    Result := ((HermesHome <> '') and DirExists(HermesHome)) or
              FileExists('D:\Hermes\home\config.yaml') or
              DirExists(UserProfile + '\.hermes');
end;

function InitializeSetup(): Boolean;
begin
  if IsRevitRunning() then
  begin
    MsgBox(
      'Autodesk Revit is currently running.' + #13#10 + #13#10 +
      'Please close all Revit windows and run the ZG MCP installer again.',
      mbError, MB_OK);
    Result := False;
    Exit;
  end;
  Result := True;
end;

function InitializeUninstall(): Boolean;
begin
  if IsRevitRunning() then
  begin
    MsgBox(
      'Autodesk Revit is currently running.' + #13#10 + #13#10 +
      'Please close all Revit windows before uninstalling ZG MCP.',
      mbError, MB_OK);
    Result := False;
    Exit;
  end;
  Result := True;
end;

procedure InitializeWizard();
var
  I: Integer;
  AddinsPath: String;
  Detected: Boolean;
begin
  RevitYears[0] := '2022';
  RevitYears[1] := '2023';
  RevitYears[2] := '2024';
  RevitYears[3] := '2025';
  RevitYears[4] := '2026';
  RevitYears[5] := '2027';

  RevitYearsPage := CreateInputOptionPage(
    wpLicense,
    'Select Revit Versions',
    'Choose which Autodesk Revit versions should receive the ZG MCP add-in.',
    'Revit versions found in %APPDATA%\Autodesk\Revit\Addins are pre-selected. The stdio shim (zg-mcp.exe) is always installed to %LOCALAPPDATA%\ZG-MCP\bin.',
    False,
    False);

  for I := 0 to 5 do
  begin
    AddinsPath := ExpandConstant('{userappdata}\Autodesk\Revit\Addins\' + RevitYears[I]);
    Detected := DirExists(AddinsPath);
    if Detected then
      RevitYearsPage.Add('Autodesk Revit ' + RevitYears[I] + ' (detected)')
    else
      RevitYearsPage.Add('Autodesk Revit ' + RevitYears[I]);
    RevitYearsPage.Values[I] := Detected;
  end;

  AiAppIds[0] := 'claude-desktop';   AiAppNames[0] := 'Claude Desktop';
  AiAppIds[1] := 'claude-code';      AiAppNames[1] := 'Claude Code';
  AiAppIds[2] := 'antigravity';      AiAppNames[2] := 'Antigravity (agy)';
  AiAppIds[3] := 'antigravity-ide';  AiAppNames[3] := 'Antigravity IDE';
  AiAppIds[4] := 'gemini-cli';       AiAppNames[4] := 'Gemini CLI';
  AiAppIds[5] := 'cursor';           AiAppNames[5] := 'Cursor';
  AiAppIds[6] := 'windsurf';         AiAppNames[6] := 'Windsurf';
  AiAppIds[7] := 'vscode';           AiAppNames[7] := 'VS Code (Copilot)';
  AiAppIds[8] := 'codex';            AiAppNames[8] := 'OpenAI Codex';
  AiAppIds[9] := 'hermes';           AiAppNames[9] := 'Hermes';

  AiAppsPage := CreateInputOptionPage(
    RevitYearsPage.ID,
    'Connect ZG MCP to these apps (optional)',
    'Automatically register zg-revit in your installed AI apps (no CLI needed).',
    'Detected apps are pre-ticked. A timestamped backup is created before any config file is edited. You can also connect or disconnect anytime inside Revit (Add-Ins -> ZG MCP).',
    False,
    False);

  for I := 0 to 9 do
  begin
    Detected := DetectAiApp(AiAppIds[I]);
    if Detected then
      AiAppsPage.Add(AiAppNames[I] + ' (detected)')
    else
      AiAppsPage.Add(AiAppNames[I]);
    AiAppsPage.Values[I] := Detected;
  end;
end;

function IsRevitYearSelected(Year: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if RevitYearsPage = nil then Exit;
  for I := 0 to 5 do
  begin
    if RevitYears[I] = Year then
    begin
      Result := RevitYearsPage.Values[I];
      Exit;
    end;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  I: Integer;
  SelectedYears, SelectedApps: String;
begin
  SelectedYears := '';
  for I := 0 to 5 do
  begin
    if RevitYearsPage.Values[I] then
    begin
      if SelectedYears <> '' then SelectedYears := SelectedYears + ', ';
      SelectedYears := SelectedYears + RevitYears[I];
    end;
  end;
  if SelectedYears = '' then SelectedYears := '(none selected — shim only)';

  SelectedApps := '';
  for I := 0 to 9 do
  begin
    if AiAppsPage.Values[I] then
    begin
      if SelectedApps <> '' then SelectedApps := SelectedApps + ', ';
      SelectedApps := SelectedApps + AiAppNames[I];
    end;
  end;
  if SelectedApps = '' then SelectedApps := '(none — configure later in Revit)';

  Result :=
    'Revit add-in versions:' + NewLine +
    Space + SelectedYears + NewLine + NewLine +
    'Add-in install root:' + NewLine +
    Space + ExpandConstant('{userappdata}\Autodesk\Revit\Addins\<year>\ZG.Mcp') + NewLine + NewLine +
    'Stdio shim path:' + NewLine +
    Space + ExpandConstant('{localappdata}\ZG-MCP\bin\zg-mcp.exe') + NewLine + NewLine +
    'Connect AI apps:' + NewLine +
    Space + SelectedApps;
end;

procedure WriteAddinManifest(Year: String);
var
  AddinsDir, ManifestPath, AssemblyPath, Xml: String;
begin
  AddinsDir := ExpandConstant('{userappdata}\Autodesk\Revit\Addins\' + Year);
  ForceDirectories(AddinsDir);
  ManifestPath := AddinsDir + '\ZG.Mcp.addin';
  AssemblyPath := AddinsDir + '\ZG.Mcp\ZG.Mcp.Revit.dll';

  Xml :=
    '<?xml version="1.0" encoding="utf-8"?>' + #13#10 +
    '<RevitAddIns>' + #13#10 +
    '  <AddIn Type="Application">' + #13#10 +
    '    <Name>ZG MCP</Name>' + #13#10 +
    '    <Assembly>' + AssemblyPath + '</Assembly>' + #13#10 +
    '    <AddInId>7B4E9C21-6D3A-4F88-9C12-5A7E3B1F40D2</AddInId>' + #13#10 +
    '    <FullClassName>ZG.Mcp.Revit.ZgMcpApplication</FullClassName>' + #13#10 +
    '    <VendorId>ZGAM</VendorId>' + #13#10 +
    '    <VendorDescription>Ziad Gamal - ZG MCP (Open-Source Revit MCP Server)</VendorDescription>' + #13#10 +
    '  </AddIn>' + #13#10 +
    '</RevitAddIns>' + #13#10;

  SaveStringToFile(ManifestPath, Xml, False);
end;

procedure ConnectSelectedAiApps();
var
  I, ResultCode: Integer;
  ShimExe: String;
begin
  ShimExe := ExpandConstant('{localappdata}\ZG-MCP\bin\zg-mcp.exe');
  if not FileExists(ShimExe) then Exit;

  for I := 0 to 9 do
  begin
    if AiAppsPage.Values[I] then
    begin
      Exec(ShimExe, 'connect --app ' + AiAppIds[I], '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    for I := 0 to 5 do
    begin
      if RevitYearsPage.Values[I] then
        WriteAddinManifest(RevitYears[I]);
    end;
    ConnectSelectedAiApps();
  end;
end;
