; ZG MCP — Per-user Inno Setup 6 installer (Revit 2022–2027 + stdio shim)
#ifndef AppVersion
  #define AppVersion "0.1.0"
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
  SelectedList: String;
begin
  SelectedList := '';
  for I := 0 to 5 do
  begin
    if RevitYearsPage.Values[I] then
    begin
      if SelectedList <> '' then SelectedList := SelectedList + ', ';
      SelectedList := SelectedList + RevitYears[I];
    end;
  end;
  if SelectedList = '' then SelectedList := '(none selected — shim only)';

  Result :=
    'Revit add-in versions:' + NewLine +
    Space + SelectedList + NewLine + NewLine +
    'Add-in install root:' + NewLine +
    Space + ExpandConstant('{userappdata}\Autodesk\Revit\Addins\<year>\ZG.Mcp') + NewLine + NewLine +
    'Stdio shim path:' + NewLine +
    Space + ExpandConstant('{localappdata}\ZG-MCP\bin\zg-mcp.exe');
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
  end;
end;
