[Setup]
AppId={{0D7B9E64-3C0B-4A53-9B55-6E2D1C7F8A40}
AppName=OpenVerse
AppVersion={#Version}
AppPublisher=Atamol
AppPublisherURL=https://github.com/Atamol/OpenVerse
AppSupportURL=https://github.com/Atamol/OpenVerse/issues
AppUpdatesURL=https://github.com/Atamol/OpenVerse/releases
AppMutex=OpenVerse.Launcher,OpenVerse.Decker
DefaultDirName={autopf}\OpenVerse
PrivilegesRequired=lowest
RedirectionGuard=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowLanguageDialog=no
UsePreviousLanguage=no
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=6
LZMABlockSize=40960
OutputBaseFilename=OpenVerse-Setup
SetupIconFile=..\tools\OpenVerse.Launcher\openverse.ico
UninstallDisplayName=OpenVerse
UninstallDisplayIcon={app}\OpenVerse.exe
ChangesAssociations=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Messages]
en.WizardSelectTasks=Setup Options
en.SelectTasksDesc=This installs OpenVerse {#Version}
en.SelectTasksLabel2=
ja.WizardSelectTasks=インストールの設定
ja.SelectTasksDesc=OpenVerse {#Version}をインストールします
ja.SelectTasksLabel2=

[CustomMessages]
en.DesktopShortcut=Create a desktop shortcut
en.StartMenuShortcuts=Create Start menu shortcuts
en.Launch=Start OpenVerse after installing
en.MoveDecks=Move decks from an older version (0.4.0 or earlier)
en.ChooseOldFolder=Choose the folder with openverse-launcher.exe
en.NoOldVersion=There are no decks of an older version in that folder. Choose the folder with openverse-launcher.exe.
en.MovingDecks=Moving the decks
en.DecksFailed=The decks couldn't be moved.
ja.DesktopShortcut=デスクトップにショートカットを作成する
ja.StartMenuShortcuts=スタートメニューにショートカットを作成する
ja.Launch=インストール後にOpenVerseを起動する
ja.MoveDecks=古いバージョン (0.4.0以前) のデッキを移動する
ja.ChooseOldFolder=openverse-launcher.exeのあるフォルダを選んでください
ja.NoOldVersion=このフォルダには古いバージョンのデッキがありません．openverse-launcher.exeのあるフォルダを選んでください．
ja.MovingDecks=デッキを移動しています
ja.DecksFailed=デッキを移動できませんでした．

[Tasks]
Name: "desktop"; Description: "{cm:DesktopShortcut}"
Name: "startmenu"; Description: "{cm:StartMenuShortcuts}"
Name: "launch"; Description: "{cm:Launch}"
Name: "decks"; Description: "{cm:MoveDecks}"; Flags: unchecked; Check: not WizardSilent

[Files]
Source: "{#Release}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[InstallDelete]
Type: files; Name: "{autodesktop}\OpenVerse.lnk"; Tasks: not desktop; Check: not Relaunch
Type: files; Name: "{autoprograms}\OpenVerse.lnk"; Tasks: not startmenu; Check: not Relaunch
Type: files; Name: "{autoprograms}\OpenVerse Deck Builder.lnk"; Tasks: not startmenu; Check: not Relaunch
Type: files; Name: "{autoprograms}\OpenVerseデッキビルダー.lnk"; Check: not Relaunch

[Icons]
Name: "{autodesktop}\OpenVerse"; Filename: "{app}\OpenVerse.exe"; Tasks: desktop; Check: not Relaunch
Name: "{autoprograms}\OpenVerse"; Filename: "{app}\OpenVerse.exe"; Tasks: startmenu; Check: not Relaunch
Name: "{autoprograms}\OpenVerse Deck Builder"; Filename: "{app}\openverse-decker.exe"; Tasks: startmenu; Check: not Relaunch

[Run]
Filename: "{app}\OpenVerse.exe"; Parameters: "--move-decks ""{code:OldFolderPath}\."" ""{tmp}\decks.txt"""; StatusMsg: "{cm:MovingDecks}"; Tasks: decks; AfterInstall: ShowAnswer
Filename: "{app}\OpenVerse.exe"; Flags: nowait skipifsilent; Tasks: launch
Filename: "{app}\OpenVerse.exe"; Flags: nowait; Check: Relaunch

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\OpenVerse\client"
Type: filesandordirs; Name: "{localappdata}\OpenVerse\engine"
Type: filesandordirs; Name: "{localappdata}\OpenVerse\decker"
Type: filesandordirs; Name: "{localappdata}\OpenVerse\log"
Type: files; Name: "{localappdata}\OpenVerse\card_master_full.csv.gz"
Type: files; Name: "{localappdata}\OpenVerse\deckcodes.db"
Type: dirifempty; Name: "{localappdata}\OpenVerse"

[Code]
var
  OldFolder: TNewPathEdit;
  OldFolderButton: TNewButton;
  OldFolderReady: Boolean;

function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

function HasDecks(Folder: String): Boolean;
begin
  Result := FileExists(Folder + '\openverse.db') or FileExists(Folder + '\server\openverse.db') or FileExists(Folder + '\decks.json');
end;

function FindOldFolder: String;
var
  Names: TArrayOfString;
  Folder: String;
  I: Integer;
begin
  Result := ExpandConstant('{%USERPROFILE}\AppData\LocalLow\Cygames\Shadowverse');
  if RegGetValueNames(HKCU, 'Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      Folder := Copy(Names[I], 1, Pos('\openverse-launcher.exe.', Lowercase(Names[I])) - 1);
      if (Folder <> '') and HasDecks(Folder) then
        Result := Folder;
    end;
end;

function OldFolderPath(Param: String): String;
begin
  Result := Trim(RemoveQuotes(Trim(OldFolder.Text)));
  if Result <> '' then
    Result := ExpandFileName(Result);
end;

procedure BrowseOldFolder(Sender: TObject);
var
  Folder: String;
begin
  Folder := OldFolder.Text;
  if BrowseForFolder(CustomMessage('ChooseOldFolder'), Folder, False) then
    OldFolder.Text := Folder;
end;

procedure ShowOldFolder(Sender: TObject);
begin
  OldFolder.Visible := WizardIsTaskSelected('decks');
  OldFolderButton.Visible := OldFolder.Visible;
end;

procedure ShowAnswer;
var
  Answer: AnsiString;
begin
  if LoadStringFromFile(ExpandConstant('{tmp}\decks.txt'), Answer) then
    MsgBox(UTF8Decode(Answer), mbInformation, MB_OK)
  else
    MsgBox(CustomMessage('DecksFailed'), mbError, MB_OK);
end;

procedure InitializeWizard;
begin
  OldFolder := TNewPathEdit.Create(WizardForm);
  OldFolder.Parent := WizardForm.SelectTasksPage;
  OldFolderButton := TNewButton.Create(WizardForm);
  OldFolderButton.Parent := WizardForm.SelectTasksPage;
  OldFolderButton.Caption := SetupMessage(msgButtonBrowse);
  OldFolderButton.OnClick := @BrowseOldFolder;
  WizardForm.TasksList.OnClickCheck := @ShowOldFolder;
end;

procedure PrepareOldFolder;
var
  List: TNewCheckListBox;
begin
  OldFolderReady := True;
  OldFolder.Text := FindOldFolder;
  if HasDecks(OldFolder.Text) and (WizardForm.PrevAppDir = '') then
    WizardSelectTasks('decks')
  else
    WizardSelectTasks('!decks');

  List := WizardForm.TasksList;
  List.Height := List.Items.Count * List.MinItemHeight + ScaleY(4);
  OldFolderButton.Width := WizardForm.CalculateButtonWidth([OldFolderButton.Caption]);
  OldFolderButton.Height := WizardForm.NextButton.Height;
  OldFolderButton.Left := List.Left + List.Width - OldFolderButton.Width;
  OldFolderButton.Top := List.Top + List.Height + ScaleY(4);
  OldFolder.Left := List.Left + ScaleX(22);
  OldFolder.Top := OldFolderButton.Top + (OldFolderButton.Height - OldFolder.Height) div 2;
  OldFolder.Width := OldFolderButton.Left - ScaleX(8) - OldFolder.Left;
  ShowOldFolder(nil);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpFinished) and WizardIsTaskSelected('launch');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Folder: String;
begin
  Result := True;
  if (CurPageID = wpSelectTasks) and WizardIsTaskSelected('decks') then
  begin
    Folder := OldFolderPath('');
    Result := (Folder <> '') and (HasDecks(Folder) or FileExists(Folder + '\openverse-launcher.exe'));
    if not Result then
    begin
      MsgBox(CustomMessage('NoOldVersion'), mbError, MB_OK);
      WizardForm.ActiveControl := OldFolder;
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then
  begin
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
    if not OldFolderReady and not WizardSilent then
      PrepareOldFolder;
  end;
end;
