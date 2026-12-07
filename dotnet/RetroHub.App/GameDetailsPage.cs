using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using Microsoft.Maui.Storage;
using RetroHub.Sync;
using UraniumUI.Dialogs;

namespace RetroHub.App;

public sealed class GameDetailsPage : ContentPage, ISpatialFocus
{
	private readonly AppState _state;

	private LibraryEntry _game;

	private readonly Button _play = new Button
	{
		Text = "Play",
		AutomationId = "GameDetailsPlay"
	};

	private readonly Button _cancelDownload = new Button
	{
		Text = "Cancel download",
		IsVisible = false
	};

	private readonly Label _downloadStatus = Text("", "GameDownloadStatus");

	private string? _downloadKey;
    bool _startingDownload;
    GameDownloadPhase? _observedDownloadPhase;

	private readonly Label _time = Text("", "GamePlaytime");

	private readonly Label _last = Text("", "GameLastPlayed");

	private readonly Label _save = Text("", "GameSaveTime");

	private readonly Label _sync = Text("", "GameSyncStatus");

	private readonly Label _history = Text("", "GameSaveHistory");

	private readonly Button _syncButton = new Button
	{
		Text = "Sync saves",
		AutomationId = "GameSync"
	};

	private readonly Button _chooseSave = new Button
	{
		Text = "Choose Xbox save",
		IsVisible = false
	};

	private readonly Label _description = Text("", "GameDescription");

	private readonly ContentView _fullDescription = new ContentView
	{
		IsVisible = false,
		AutomationId = "FullDescriptionSpoilerDisclosure"
	};

	private readonly Button _descriptionSource = new Button
	{
		Text = "Wikipedia contributors · CC BY-SA 4.0",
		IsVisible = false,
		AutomationId = "GameDescriptionSource"
	};

	private CancellationTokenSource? _descriptionWork;

	private bool _visible;

	private bool _refreshing;

	private bool _refreshAgain;

	private string? _sourceUrl;

	private readonly Label _metadata = Text("", "GameTagsAndSeries");
    readonly Label _devices=Text("Checking devices…","GameDevices");
    readonly Label _spaceRequired=Text("Checking…","GameSpaceRequired");
    readonly Label _storageDetails=Text("Checking storage…","GameStorageDetails");
    readonly ProgressBar _downloadBar=new() { AutomationId="GameInstallProgress",IsVisible=false,HeightRequest=8,ProgressColor=Color.FromArgb("#22B8E8") };
    readonly Label _downloadStats=Text("","GameDownloadStats");
    readonly ActivityIndicator _downloadBusy=new() { AutomationId="GameInstallBusy",IsVisible=false,Color=Color.FromArgb("#2877CC"),HeightRequest=24,HorizontalOptions=LayoutOptions.Start };
    Microsoft.Maui.Dispatching.IDispatcherTimer? _downloadTicker;
    readonly VerticalStackLayout _transferPanel=new() { Padding=new Thickness(24,12),Spacing=8 };
    bool _openingGame,_checkingDevices;
    Microsoft.Maui.Dispatching.IDispatcherTimer? _deviceTimer;

	public GameDetailsPage(AppState state, LibraryEntry game, IReadOnlyList<LibraryGameVersion>? versions = null)
	{
		_state = state;
		_game = game;
		Title = game.Title;
		BackgroundColor = LibraryPresentation.Background;
		Label label = Text(game.Title, "GameDetailsTitle");
		bool flag = game.SystemName.Equals("xbox", StringComparison.OrdinalIgnoreCase) || game.SystemName.Equals("xiso", StringComparison.OrdinalIgnoreCase);
		label.FontSize = Chrome.Dp(32.0);
		label.FontAttributes = FontAttributes.Bold;
		Chrome.Plain(_descriptionSource);
		_descriptionSource.Clicked += async (object? _, EventArgs _) =>
		{
			string? sourceUrl = _sourceUrl;
			if (sourceUrl != null)
			{
				await Launcher.Default.OpenAsync(sourceUrl);
			}
		};
		Button play = _play;
		play.IsEnabled = LibraryText.CanPlay(game);
		Chrome.Primary(play);
		play.Text = "▶  PLAY";
		play.BackgroundColor = Color.FromArgb("#1AA34A");
		play.TextColor = Colors.White;
		play.BorderWidth = 0.0;
		play.FontSize = 17.0;
		play.MinimumWidthRequest = 170.0;
		play.MinimumHeightRequest = 46.0;
		play.HeightRequest = 46.0;
		play.Padding = new Thickness(24.0, 12.0);
        play.Clicked += async (_,_)=>await PrimaryActionAsync();
        Chrome.Plain(_cancelDownload);
        _cancelDownload.Clicked += (_,_)=>_state.Downloads.Cancel(_downloadKey);
        _storageDetails.FontSize=14;_storageDetails.TextColor=Palette.Muted;
        _downloadStats.FontSize=14;_downloadStats.IsVisible=false;_spaceRequired.FontSize=12;
        _transferPanel.Add(_devices);_transferPanel.Add(_storageDetails);_transferPanel.Add(_downloadStatus);
        _transferPanel.Add(_downloadBar);_transferPanel.Add(_downloadBusy);_transferPanel.Add(_downloadStats);_transferPanel.Add(_cancelDownload);
        _downloadStatus.IsVisible=false;UpdatePrimaryAction();
		Chrome.Plain(_syncButton);
		Chrome.Plain(_chooseSave);
		_chooseSave.Clicked += async (object? _, EventArgs _) =>
		{
			Catalog? catalog2 = _state.Catalog;
			if (catalog2 != null)
			{
				FileStore? files = _state.Files;
				if (files != null)
				{
					bool xbox360 = ConsoleFolders.SystemFromName(_game.SystemName) == "xbox360";
					IReadOnlyList<ManifestSnapshot> source = xbox360 ? catalog2.UnifiedSnapshots(_game.Id) : catalog2.Snapshots(_game.Id);
					HashSet<string> parents = source.SelectMany((ManifestSnapshot s) => s.ParentIds).ToHashSet();
					ManifestSnapshot[] choices = source.Where((ManifestSnapshot s) => !parents.Contains(s.Id)).ToArray();
					string[] labels = choices.Select((ManifestSnapshot s) => $"{DateTimeOffset.Parse(s.CreatedAt).ToLocalTime():g} · {((s.AuthorDeviceId == catalog2.DeviceId) ? "this device" : "paired device")} · {s.Id.Substring(0, Math.Min(s.Id.Length, 6))}").ToArray();
					int num = Array.IndexOf(labels, await DisplayActionSheetAsync("Choose progress to use · both histories are retained", "Cancel", null, labels));
					if (num >= 0)
					{
						try
						{
							if (!files.Contains(choices[num].ContentHash))
							{
								throw new IOException("Sync this save's files before choosing it.");
							}
							catalog2.ResolveSaveConflict(_game.Id, choices[num].Id, includeMatchingGames: xbox360);
							await _state.SyncAllAsync();
							Refresh();
						}
						catch (Exception ex)
						{
							_sync.Text = ex.Message;
						}
					}
				}
			}
		};
		_syncButton.Clicked += async (object? _, EventArgs _) =>
		{
			_syncButton.IsEnabled = false;
			_sync.Text = "Syncing saves…";
			try
			{
				await state.SyncAllAsync();
				Refresh();
			}
			catch (Exception ex)
			{
				_sync.Text = "Sync pending: " + ex.Message;
			}
			finally
			{
				_syncButton.IsEnabled = true;
			}
		};
		FlexLayout flexLayout = new FlexLayout
		{
			Direction = FlexDirection.Row,
			Wrap = FlexWrap.Wrap,
			AlignItems = FlexAlignItems.Center,
			Padding = new Thickness(18.0, 10.0),
			BackgroundColor = LibraryPresentation.Panel
		};
		flexLayout.Add(play);
		flexLayout.Add(LibraryPresentation.Stat("Save sync", _sync));
		flexLayout.Add(LibraryPresentation.Stat("Last played", _last));
		flexLayout.Add(LibraryPresentation.Stat("Play time", _time));
        flexLayout.Add(LibraryPresentation.Stat("Space required",_spaceRequired));
		VerticalStackLayout verticalStackLayout = new VerticalStackLayout
		{
			Padding = new Thickness(24.0, 20.0),
			Spacing = 18.0
		};
		verticalStackLayout.Add(LibraryPresentation.Heading("About this game"));
		verticalStackLayout.Add(_description);
		verticalStackLayout.Add(_fullDescription);
		verticalStackLayout.Add(_descriptionSource);
		verticalStackLayout.Add(_metadata);
		Catalog? catalog = state.Catalog;
		if (catalog != null)
		{
			verticalStackLayout.Add(WikipediaCoverService.Attribution(catalog, game.Id));
		}

		bool xbox360 = ConsoleFolders.SystemFromName(game.SystemName) == "xbox360";
		verticalStackLayout.Add(Text(flag ? "Xbox restores synced in-game saves before launch. Choose Continue/Load inside the game's own menu."
            : xbox360 ? "Play prepares your latest in-game save. Choose Continue or Load inside the game."
            : "Play resumes your newest compatible save state available on this device, including synced states.", "GameAutoResumeHelp"));
		verticalStackLayout.Add(LibraryPresentation.Heading("Saved progress"));
		verticalStackLayout.Add(_save);
		FlexLayout flexLayout2 = new FlexLayout
		{
			Direction = FlexDirection.Row,
			Wrap = FlexWrap.Wrap
		};
		flexLayout2.Add(_syncButton);
		flexLayout2.Add(_chooseSave);
		verticalStackLayout.Add(flexLayout2);
		verticalStackLayout.Add(Text("Saves sync directly with paired devices. Playtime excludes paused time.", "GameSyncHelp"));
		verticalStackLayout.Add(LibraryPresentation.Heading(flag ? "Xbox in-game saves" : "Recent save states"));
		verticalStackLayout.Add(_history);
		Button button = new Button
		{
			Text = "Import save",
			AutomationId = "GameImportSave"
		};
		Button button2 = new Button
		{
			Text = "Remove from library",
			AutomationId = "GameRemove"
		};
		Chrome.Plain(button);
		Chrome.Plain(button2);
		button.Clicked += async (object? _, EventArgs _) =>
		{
			await ImportSaveAsync();
		};
		button2.Clicked += async (object? _, EventArgs _) =>
		{
			await RemoveGameAsync();
		};
		verticalStackLayout.Add(LibraryPresentation.Disclosure("Manage game", new VerticalStackLayout
		{
			Spacing = 8.0,
			Children = 
			{
				(IView)button,
				(IView)button2
			}
		}));
        if (versions is { Count: > 1 })
        {
            var choices = new VerticalStackLayout { Spacing = 8 };
            foreach (var version in versions)
            {
                var other = version.Game;
                if (other.Id == game.Id)
                {
                    choices.Add(Text("Current version · " + version.FileTitle, "CurrentGameVersion"));
                    continue;
                }
                var select = Chrome.Plain(new Button { Text = version.FileTitle + (other.Local ? " · Installed" : ""),
                    AutomationId = "GameVersion-" + other.Id });
                select.Clicked += async (_, _) => await Navigation.PushAsync(new GameDetailsPage(state, other));
                choices.Add(select);
            }
            verticalStackLayout.Add(LibraryPresentation.Disclosure("Game versions", choices));
        }
		Content = new ScrollView
		{
			Content = new VerticalStackLayout
			{
				Spacing = 0.0,
				Children = 
				{
					(IView)LibraryPresentation.Hero(game, compact: false, state.Catalog),
					(IView)flexLayout,
                    (IView)_transferPanel,
					(IView)verticalStackLayout
				}
			}
		};
	}

    protected override async void OnAppearing()
    {
        _visible=true;
        if(_deviceTimer is null)
        {
            _deviceTimer=Dispatcher.CreateTimer();_deviceTimer.Interval=TimeSpan.FromSeconds(5);
            _deviceTimer.Tick+=(_,_)=>RefreshDevices();
        }
        _deviceTimer.Start();
        if(_downloadTicker is null)
        {
            _downloadTicker=Dispatcher.CreateTimer();_downloadTicker.Interval=TimeSpan.FromMilliseconds(250);
            _downloadTicker.Tick+=(_,_)=>ShowTransferProgress();
        }
        _downloadTicker.Start();
        _state.LibraryChanged-=MetadataChanged;_state.LibraryChanged+=MetadataChanged;
        _fullDescription.IsVisible=false;_fullDescription.Content=null;base.OnAppearing();
        try
        {
            await _state.EnsureAsync();Refresh();
            if(_state.Catalog is not {} catalog)return;
            _descriptionWork?.Cancel();_descriptionWork=new();var token=_descriptionWork.Token;
            var cached=await Task.Run(()=>catalog.OfflineDescriptionFor(_game)??catalog.Description(_game.Id),token);
            if(token.IsCancellationRequested||!_visible)return;
            ShowDescription(cached);
            if(cached is not {Text.Length:>0}&&Preferences.Get("onlineDescriptionFallback",false))
            {
                _description.Text+="\nFull source lookup queued; plot text stays hidden.";
                try{ShowDescription(await ArtworkService.DescribeAsync(catalog,_game,token));}
                catch(OperationCanceledException){}catch(Exception){if(cached is null)_description.Text+="\nFull source description unavailable.";}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(_visible)_sync.Text=ex.Message;}
    }

    private async Task ImportSaveAsync()
    {
        try
        {
            await _state.EnsureAsync();var picked=await FilePicker.Default.PickAsync();
            if(picked is null||_state.Files is not {} files||_state.Catalog is not {} catalog)return;
            await using var stream=await picked.OpenReadAsync();
            await Task.Run(()=>
            {
                var hash=files.Import(stream);catalog.NoteFile(hash,files.Length(hash));
                catalog.AddSnapshot(Guid.NewGuid().ToString("N"),_game.Id,hash,_state.Credentials.LocalDeviceId,catalog.SingleTip(_game.Id),DateTimeOffset.UtcNow);
            });
            Refresh();
        }
        catch(Exception ex){_sync.Text="Save import: "+ex.Message;}
    }
    private async Task RemoveGameAsync()
    {
        try
        {
            bool confirmed;
            if(Handler?.MauiContext?.Services.GetService<IDialogService>() is DefaultDialogService dialog)
            {
                dialog.WithPage(this);
                var prompt=dialog.DisplayViewAsync("Remove this game from the library?",new Label {Text="The file stays on disk.",TextColor=Palette.Text,Padding=16},"Remove","Cancel");
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80),ControllerNavigation.SyncVisible);
                try{confirmed=await prompt;}finally{ControllerNavigation.SyncVisible();}
            }
            else confirmed=await DisplayAlertAsync("Remove this game from the library?","The file stays on disk.","Remove","Cancel");
            if(!confirmed||_state.Catalog is not {} catalog)return;
            await Task.Run(()=>catalog.RemoveGame(_game.Id));RecentPlay.Forget(_game.Id);await Navigation.PopAsync();
        }
        catch(Exception ex){_sync.Text="Library: "+ex.Message;}
    }

	private void MetadataChanged()
	{
		Dispatcher.Dispatch(Refresh);
	}

	protected override void OnDisappearing()
	{
		_visible = false;
        _deviceTimer?.Stop();
		_state.LibraryChanged -= MetadataChanged;
		_descriptionWork?.Cancel();
        _downloadTicker?.Stop();
		base.OnDisappearing();
	}

    private async void ShowDescription(GameDescription? description)
    {
        string about;
        try{about=await Task.Run(()=>_state.Catalog?.SpoilerFreeAbout(_game,description)??"Spoiler-free metadata is not available yet.");}
        catch(Exception){return;}
        if(!_visible)return;
        _description.Text=about;string raw=description?.Text??"";
        _fullDescription.IsVisible=raw.Length>0;
        _fullDescription.Content=raw.Length>0?LibraryPresentation.Disclosure("Full Wikipedia text · spoilers",Text(raw,"FullWikipediaDescription")):null;
        _sourceUrl=description?.SourceUrl;_descriptionSource.IsVisible=description is {Text.Length:>0,SourceUrl.Length:>0};
    }

    private async void Refresh()
    {
        if(_state.Catalog is not {} catalog)return;
        if(_refreshing){_refreshAgain=true;return;}_refreshing=true;
        try
        {
            var current=_game;
            var data=await Task.Run(()=>
            {
                var game=catalog.UnifiedGame(current.Id)??current;
                return (Game:game,About:catalog.SpoilerFreeAbout(game,catalog.Description(game.Id)),Metadata:catalog.Insight(game.Id),
                    Activity:catalog.UnifiedActivity(game.Id),States:catalog.UnifiedStates(game.Id),
                    Snapshot:catalog.UnifiedSnapshots(game.Id).FirstOrDefault(),
                    Sync:_state.SaveSyncText(game.Id),Conflict:catalog.Conflicts(game.Id,
                        includeMatchingGames: ConsoleFolders.SystemFromName(game.SystemName) == "xbox360").Count>0,
                    Devices:catalog.GameDevicesText(game.Id),Storage:GameInstallStorage.Read(_state,game.Id),DownloadKey:catalog.GameFileHash(game.Id));
            });
            if(!_visible)return;
            _game=data.Game;_downloadKey=data.DownloadKey;_description.Text=data.About;
            ShowStorage(data.Storage);
            var metadata=data.Metadata;
            _metadata.Text=metadata is null?"Tags · unclassified. Enable the metadata queue in Options.":
                "AI tags · "+(metadata.Tags.Count>0?string.Join(" · ",metadata.Tags.Select(t=>t.Tag)):"Unclassified")+
                "\nSeries · "+(metadata.Series.Length>0?metadata.Series+" ("+metadata.SeriesSource+")":"Unknown")+
                (metadata.Views is {} views?$"\nWikipedia interest · {views:N0} article views ({metadata.ViewsMonth})":"\nWikipedia interest · unknown");
            UpdatePrimaryAction();
            _devices.Text=data.Devices.Length>0?"Available on\n"+data.Devices:"No device has confirmed a copy yet. Reconnect the device holding this game.";
            var activity=data.Activity;
            _time.Text=$"{activity.Played.TotalHours:0.0} hours · {(long)activity.Played.TotalMinutes} minutes";
            _last.Text=activity.LastPlayed is {} last?last.ToLocalTime().ToString("g"):"Not played yet";
            var states=data.States;var latest=states.FirstOrDefault();var snapshot=data.Snapshot;
            bool xbox360 = ConsoleFolders.SystemFromName(_game.SystemName) == "xbox360";
            _save.Text=latest is null?"Latest state · no save state yet":$"Latest state · {latest.CreatedAt.ToLocalTime():f}";
            if(snapshot is not null&&DateTimeOffset.TryParse(snapshot.CreatedAt,out var at))
                _save.Text+=$"\n{(xbox360 ? "Latest in-game save" : "In-game save snapshot")} · {at.ToLocalTime():f}";
            _sync.Text=data.Sync;
            bool xbox=_game.SystemName.Equals("xbox",StringComparison.OrdinalIgnoreCase)||_game.SystemName.Equals("xiso",StringComparison.OrdinalIgnoreCase);
            _chooseSave.IsVisible=(xbox||xbox360)&&data.Conflict;
            _history.Text=states.Count==0?"Use Menu + Select during play, or Options → Save state.":
                string.Join("\n",states.Take(8).Select(s=>$"{s.CreatedAt.ToLocalTime():g} · {s.Size/1048576d:0.0} MB · {(s.AuthorDeviceId==catalog.DeviceId?"this device":"paired device")}"));
            if(xbox)
            {
                _save.Text=snapshot is not null&&DateTimeOffset.TryParse(snapshot.CreatedAt,out var saved)?$"In-game save snapshot · {saved.ToLocalTime():f}":"In-game save · no snapshot yet";
                _history.Text="Xbox: save through the game's own Save menu, then Exit game. Normal saves sync between hakuX and xemu; their save states are incompatible.";
            }
            else if (xbox360 && OperatingSystem.IsWindows() && states.Count == 0)
                _history.Text = "Save inside the game, then exit to sync your progress.";
        }
        catch(Exception ex){if(_visible)_sync.Text="Status unavailable: "+ex.Message;}
        finally{_refreshing=false;if(_refreshAgain&&_visible){_refreshAgain=false;Refresh();}}
    }
    async void RefreshDevices()
    {
        if(_checkingDevices||!_visible||_state.Catalog is not {} catalog)return;
        _checkingDevices=true;
        try
        {
            string id=_game.Id;var data=await Task.Run(()=>(Devices:catalog.GameDevicesText(id),Storage:GameInstallStorage.Read(_state,id)));
            if(_visible&&id==_game.Id)
            {
                _devices.Text=data.Devices.Length>0?"Available on\n"+data.Devices:"No device has confirmed a copy yet.";
                ShowStorage(data.Storage);
            }
        }
        catch(Exception){}
        finally{_checkingDevices=false;}
    }
    void UpdatePrimaryAction()
    {
        bool supported=EmulatorChoice.For(_game.SystemName,System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture) is not null;
        bool installing=_startingDownload||_state.Downloads.Snapshot(_downloadKey)?.Active==true;
        _play.IsEnabled=supported&&!_openingGame&&!installing;
        string caption=!supported?"Unsupported on this device":installing?"INSTALLING…":_openingGame?"STARTING…":_game.Local?"▶  PLAY":"↓  INSTALL";
        if(_play.Text==caption)return;
        ControllerNavigation.Restyle(_play,()=>
        {
            _play.Text=caption;_play.BackgroundColor=Color.FromArgb(_game.Local?"#1AA34A":"#2877CC");_play.TextColor=Colors.White;
        });
    }
    void ShowStorage(GameInstallStorage storage)
    {
        _spaceRequired.Text=_game.Local?"Installed":storage.Total>0?InstallDisplay.Size(storage.Required):"Unknown";
        string size=storage.Total>0?InstallDisplay.Size(storage.Total):"unknown until the source connects";
        _storageDetails.Text="Game size · "+size+(storage.Free is {} free?" · Free on this device · "+InstallDisplay.Size(free):" · Free space unavailable");
        if(!_game.Local&&storage.Existing>0)_storageDetails.Text+="\nAlready downloaded · "+InstallDisplay.Size(storage.Existing)+" · Still needed · "+InstallDisplay.Size(storage.Required);
        bool insufficient=!_game.Local&&storage.Total>0&&storage.Free is {} available&&storage.Required>available;
        _storageDetails.TextColor=insufficient?Color.FromArgb("#FFB86B"):Palette.Muted;
        if(insufficient)_storageDetails.Text+=" · Not enough free space";
    }
    void ShowTransferProgress()
    {
        if(!_visible||_state.Downloads.Snapshot(_downloadKey) is not {} job)return;
        var progress=job.Progress;
        _downloadBar.IsVisible=true;_downloadBar.Progress=progress.Fraction;
        _downloadBar.ProgressColor=Color.FromArgb("#22B8E8");
        _downloadStatus.IsVisible=true;_downloadStats.IsVisible=true;_cancelDownload.IsVisible=job.Active;
        _downloadBusy.IsVisible=job.Active&&(progress.Total<=0||job.Message is not null);
        _downloadBusy.IsRunning=_downloadBusy.IsVisible;
        _downloadStatus.Text=job.Message??(progress.Verifying?"Download complete · verifying game files…":
            $"Downloading · {InstallDisplay.Size(progress.Received)} / {(progress.Total>0?InstallDisplay.Size(progress.Total):"unknown size")}"+
            (progress.Total>0?$" · {progress.Fraction*100:0}%":""));
        _downloadStats.Text=job.Phase switch
        {
            GameDownloadPhase.Queued=>"Waiting for the current download to finish.",
            GameDownloadPhase.Completed=>"Installation complete.",
            GameDownloadPhase.Paused=>"Downloaded data is kept for resume.",
            GameDownloadPhase.Failed=>"Select INSTALL to retry.",
            _=>progress.Verifying?"Checking the download before installation completes.":
                (progress.BytesPerSecond>0?InstallDisplay.Size((long)progress.BytesPerSecond)+"/s":"Waiting for data…")+" · "+InstallDisplay.TimeLeft(progress.Remaining)
        };
        if(job.Phase==GameDownloadPhase.Completed)_game=_game with {Local=true};
        if(job.Active&&progress.Total>0)_spaceRequired.Text=InstallDisplay.Size(InstallDisplay.Required(progress.Total,progress.Received));
        UpdatePrimaryAction();
        if(_observedDownloadPhase!=job.Phase){_observedDownloadPhase=job.Phase;Refresh();}
    }
    async Task PrimaryActionAsync()
    {
        if(_openingGame||_startingDownload||_state.Downloads.Snapshot(_downloadKey)?.Active==true)return;
        if(!_game.Local){await InstallAsync();return;}
        _openingGame=true;UpdatePrimaryAction();
        try{if(_visible)await Navigation.PushAsync(new EmulatorPage(_state,_game));}
        catch(Exception ex){_downloadStatus.Text=ex.Message;_downloadStatus.IsVisible=true;}
        finally{_openingGame=false;UpdatePrimaryAction();}
    }
    async Task InstallAsync()
    {
        if(_startingDownload||_state.Downloads.Snapshot(_downloadKey)?.Active==true)return;
        _startingDownload=true;UpdatePrimaryAction();
        _downloadStatus.IsVisible=true;_downloadStatus.Text="Preparing installation…";
        try
        {
            var operation=await _state.StartGameInstallAsync(_game.Id);
            _downloadKey=operation.Snapshot().Key;_observedDownloadPhase=null;ShowTransferProgress();
        }
        catch(Exception ex){_downloadStatus.Text=ex.Message;}
        finally{_startingDownload=false;UpdatePrimaryAction();}
    }

	private static Label Text(string text, string id)
	{
		return new Label
		{
			Text = text,
			AutomationId = id,
			FontSize = 16.0,
			TextColor = Palette.Text,
			HorizontalTextAlignment = TextAlignment.Start
		};
	}
}
