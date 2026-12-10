using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using RetroHub.Sync;

namespace RetroHub.App;

// Home moves focus by on-screen position. Every other page keeps the original linear order.
public interface ISpatialFocus
{
}

internal interface IAppOptionsPage { void Dismiss(); }

public interface IConsoleFocus
{
    VisualElement FocusElement { get; }
    bool PrefersInitialFocus { get; }
    void SetControllerFocus(bool focused);
    bool Invoke();
}

// Controller and keyboard focus for the app screens. Emulator engines are not involved.
public static class ControllerNavigation
{
    public static int RepeatInterval(bool horizontal,double heldMilliseconds)=>
        horizontal&&_highlighted?.View is RecentMediaScene?CoverFlowRepeat.IntervalMilliseconds(heldMilliseconds):150;
    const string ToolbarMarker = "\u25BA ";

    static readonly HashSet<Element> _watched = new();
    static List<FocusTarget> _targets = new();
    static NavigationPage? _navigation;
    static INotifyCollectionChanged? _toolbar;
    static Page? _page;
    static FocusTarget? _highlighted;
    static int _focusIndex = -1;
    static bool _userMoved;
    static bool _retargetQueued;
    static long _lastBackMs;
    static long _lastToggleMs;
    static long _lastOptionsMs;
    static bool _openingAppOptions;
    static bool _goingBack;
    sealed record ScrollMemory(WeakReference<ScrollView> View,string? Key,double X,double Y);
    sealed record PageMemory(WeakReference<VisualElement>? View,string? Key,List<ScrollMemory> Scrolls,bool Pinned=false);
    static readonly ConditionalWeakTable<Page,PageMemory> Memories=new();
    static long _inputRevision;
    static void OnInput(Page page)
    {
        _inputRevision++;
        if(Memories.TryGetValue(page,out var memory)&&memory.Pinned)Remember(page,memory with {Pinned=false});
    }
    internal static void Restyle(VisualElement view,Action change)
    {
        var highlighted=_highlighted;
        bool selected=ReferenceEquals(highlighted?.View,view);
        if(selected)highlighted!.Restore();
        change();
        if(selected)highlighted!.Highlight();
    }

    static IEnumerable<ScrollView> Scrolls(Page page)
    {
        var seen=new HashSet<Element>();var pending=new Stack<Element>();pending.Push(page);
        while(pending.TryPop(out var element))
        {
            if(!seen.Add(element))continue;
            if(element is ScrollView scroll)yield return scroll;
            foreach(var child in Children(element))pending.Push(child);
        }
    }
    static PageMemory Capture(Page page)
    {
        Memories.TryGetValue(page,out var previous);
        var view=ReferenceEquals(_page,page)?_highlighted?.View:null;
        return new(view is null?previous?.View:new(view),view?.AutomationId??previous?.Key,
            Scrolls(page).Select(s=>new ScrollMemory(new(s),s.AutomationId,s.ScrollX,s.ScrollY)).ToList());
    }
    static void Remember(Page page,PageMemory memory){Memories.Remove(page);Memories.Add(page,memory);}
    internal static void RememberSelection(Page page,VisualElement? view)
    {
        OnInput(page);
        if(ReferenceEquals(_page,page)&&view is not null)
        {
            var targets=Collect(page);int index=targets.FindIndex(t=>ReferenceEquals(t.View,view));
            if(index>=0)Apply(index,targets,reveal:false);
        }
        Remember(page,Capture(page) with {Pinned=true});
    }
    // A rebuild may replace every cover/ScrollView. Restore by stable IDs after
    // layout, unless a newer user action has already chosen a different target.
    internal static Action PreserveView(Page page, bool preferCoverFlow = false)
    {
        var memory=Memories.TryGetValue(page,out var saved)&&saved.Pinned?saved:Capture(page);
        Remember(page,memory);long revision=_inputRevision;
        return ()=>page.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(60),()=>
        {
            if(revision!=_inputRevision||!IsVisiblePage(page)||!ReferenceEquals(_page,page))return;
            if(preferCoverFlow&&!_userMoved&&FindEditing(page) is null&&FindFocusedPicker(page) is null)
            {
                var targets=Collect(page);
                int index=targets.FindIndex(target=>target is ConsoleTarget { PrefersInitial:true, Host:RecentMediaScene });
                if(index>=0){Apply(index,targets,reveal:false);return;}
            }
            Restore(page,memory,afterNavigation:false);
        });
    }
    static bool Restore(Page page,PageMemory memory,bool afterNavigation=true)
    {
        var targets=Collect(page);VisualElement? prior=null;memory.View?.TryGetTarget(out prior);
        int index=targets.FindIndex(t=>ReferenceEquals(t.View,prior)&&prior is not null);
        if(index<0&&!string.IsNullOrEmpty(memory.Key))index=targets.FindIndex(t=>t.View?.AutomationId==memory.Key);
        if(index<0)return false;
        _nextReveal=null;
        Apply(index,targets,reveal:false);_userMoved=true;
        bool discoverRefresh = !afterNavigation && page is HomePage { IsDiscover:true };
        RestoreScrolls(page,memory,keepAnimating:discoverRefresh);
        if(discoverRefresh)
        {
            Remember(page,memory with {Pinned=false});
            return true;
        }
        // Android can recreate its native ScrollViews during the pop transition.
        // Keep the pre-navigation snapshot until that layout has settled.
        long revision=_inputRevision;
        page.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(350),()=>
        {
            if(revision!=_inputRevision||!ReferenceEquals(_page,page)||!IsVisiblePage(page))return;
            RestoreScrolls(page,memory);Remember(page,memory with {Pinned=false});
        });
        return true;
    }
    static void RestoreScrolls(Page page,PageMemory memory,bool keepAnimating=false)
    {
        var scrolls=Scrolls(page).ToArray();
        foreach(var saved in memory.Scrolls)
        {
            saved.View.TryGetTarget(out var priorScroll);
            var scroll=scrolls.FirstOrDefault(s=>ReferenceEquals(s,priorScroll))??
                (string.IsNullOrEmpty(saved.Key)?null:scrolls.FirstOrDefault(s=>s.AutomationId==saved.Key));
            if(scroll is null || (keepAnimating && scroll.AnimationIsRunning("ControllerScroll")))continue;
            scroll.AbortAnimation("ControllerScroll");
            if(Math.Abs(scroll.ScrollX-saved.X)>=1 || Math.Abs(scroll.ScrollY-saved.Y)>=1)
                _=scroll.ScrollToAsync(saved.X,saved.Y,false);
#if ANDROID && DEBUG
            Android.Util.Log.Debug("RetroHubFocus",$"restore {saved.Key}: x={saved.X:0.0} y={saved.Y:0.0} viewport={scroll.Width:0}x{scroll.Height:0}");
#endif
        }
    }

    public static bool ToggleAppOptions()
    {
        if(BootSequence.IsRunning) return true;
        var page=VisiblePage();
        if(page is not null)OnInput(page);
        if(page is IAppOptionsPage options) { options.Dismiss();return true; }
        if(page is not HomePage home) return false;
        if(_openingAppOptions) return true;
        _openingAppOptions=true;
        _=Open();return true;
        async Task Open() { try { await home.OpenOptionsAsync(); } finally { _openingAppOptions=false; } }
    }

    public static void Attach(Window window)
    {
        window.Created += (_, _) => Bind(window);
        window.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Window.Page))
                Bind(window);
        };
        if (window.Page != null)
            Bind(window);
    }

    public static bool Move(int direction, bool horizontal)
    {
        if (direction == 0)
            return false;
        if (BootSequence.IsRunning)
            return true;
        var page = VisiblePage();
        if (page is null)
            return false;
        OnInput(page);
        if (!ReferenceEquals(_page, page))
            Adopt(page);
        if (page is EmulatorPage play && play.OptionsOpen)
        {
            play.MoveOption(direction);
            return true;
        }
        _userMoved = true;
        var editing = FindEditing(page);
        if (editing is not null && horizontal)
        {
            // Left/right belong to the text cursor while an entry is being edited.
            Show(editing);
            return false;
        }
        if (editing is not null)
        {
            PlaceOn(editing);
            UnfocusInput(page, editing);
        }
        else if (FindFocusedPicker(page) is Picker picker)
        {
            PlaceOn(picker);
            UnfocusInput(page, picker);
        }
        else
        {
            EnsureFocusAlive();
        }
        if (page is ISpatialFocus)
        {
            if(horizontal&&_highlighted?.View is IHorizontalFocus row) return row.MoveHorizontal(direction);
            return StepSpatial(direction, horizontal);
        }
        return Step(direction);
    }

    public static bool Activate()
    {
        if (BootSequence.TrySkip())
            return true;
        var page = VisiblePage();
        if (page is null)
            return false;
        OnInput(page);
        if (!ReferenceEquals(_page, page))
            Adopt(page);
        if (page is EmulatorPage play && play.OptionsOpen)
            return play.ActivateFocusedOption();
        if (FindEditing(page) is not null)
            return false;
        _userMoved = true;
        EnsureFocusAlive();
        if (_focusIndex < 0)
        {
            FocusFirst();
            return _focusIndex >= 0;
        }
        return _focusIndex < _targets.Count && _targets[_focusIndex].Activate();
    }

    public static bool ToggleFullscreen()
    {
        if (BootSequence.IsRunning)
            return true;
        var now = Environment.TickCount64;
        if (now - _lastToggleMs < 80)
            return true;
        var page = VisiblePage();
        if (page is not EmulatorPage play || !play.SupportsFullscreen)
            return false;
        _lastToggleMs = now;
        if (!ReferenceEquals(_page, page))
            Adopt(page);
        play.ToggleFullscreen();
        return true;
    }

    public static void OpenPlayOptions()
    {
        if (VisiblePage() is EmulatorPage { OptionsOpen: false }) TogglePlayOptions();
    }

    public static bool TogglePlayOptions()
    {
        if (BootSequence.IsRunning)
            return true;
        var now = Environment.TickCount64;
        if (now - _lastOptionsMs < 80)
            return true;
        var page = VisiblePage();
        if (page is not EmulatorPage play || !play.SupportsFullscreen)
            return false;
        _lastOptionsMs = now;
        if (!ReferenceEquals(_page, page))
            Adopt(page);
        play.ToggleOptions();
        return true;
    }

    // On the play page the pad belongs to the game until the options overlay
    // is open. Everywhere else it still moves focus.
    public static bool PlayPadMovesFocus()
    {
        var page = VisiblePage();
        var options = page is EmulatorPage play && play.OptionsOpen;
        return XboxPadMap.PadMovesFocus(page is EmulatorPage, options);
    }

    public static bool CanChangeSection() => !BootSequence.IsRunning && _navigation is not null
        && _navigation.Navigation.ModalStack.Count == 0
        && VisiblePage() is HomePage or ConsolesPage or PeersPage;

    internal static bool CanToggleLibraryFullscreen() =>
        CanChangeSection() && VisiblePage() is HomePage { IsDiscover: false };

    public static void ChangeSection(int direction)
    {
        if (direction == 0 || !CanChangeSection()) return;
        if (_navigation!.Navigation.NavigationStack.FirstOrDefault() is HomePage home)
            _ = home.ChangeSectionAsync(direction);
    }

    internal static void SwitchLibraryView(SectionTriggers shoulders, XboxPadSource source)
    {
        var page = VisiblePage() as HomePage;
        int direction = shoulders.Update(source.LeftShoulder ? 1 : 0, source.RightShoulder ? 1 : 0,
            page is not null && CanChangeSection());
        if (direction != 0) _ = page!.SwitchLibraryViewAsync(direction);
    }

    public static EmulatorEngine? PlayEngine()
    {
        return VisiblePage() is EmulatorPage play ? play.Engine : null;
    }

    public static bool CanSavePlayState() => VisiblePage() is EmulatorPage { IsRunning: true };

    public static void SavePlayState()
    {
        if (VisiblePage() is EmulatorPage play)
            play.QuickSave();
    }

    public static bool Back()
    {
        if (_goingBack) return true;
        if (BootSequence.TrySkip())
            return true;
        var now = Environment.TickCount64;
        if (now - _lastBackMs < 80)
            return true;
        _lastBackMs = now;
        var page = VisiblePage();
        if (page is null)
            return false;
        OnInput(page);
        if (!ReferenceEquals(_page, page))
            Adopt(page);
        if (FindEditing(page) is InputView editing)
        {
            UnfocusInput(page, editing);
            _userMoved = true;
            return true;
        }
        if (FindFocusedPicker(page) is Picker openPicker)
        {
            UnfocusInput(page, openPicker);
            _userMoved = true;
            return true;
        }
        if(page is IAppOptionsPage options) { options.Dismiss();return true; }
        if (page is EmulatorPage play)
        {
            var action = PlayControllerMap.East(play.OptionsOpen, play.IsFullscreen, OperatingSystem.IsAndroid());
            if(action==PlayEastAction.ShowOptions){play.ToggleOptions();_userMoved=true;return true;}
            if (action == PlayEastAction.ExitFullscreen)
            {
                play.ExitFullscreen();
                _userMoved = true;
                return true;
            }
            if (action == PlayEastAction.DismissOptions)
            {
                play.BackInOptions();
                _userMoved = true;
                return true;
            }
        }
        if (page.Navigation?.ModalStack is { Count: > 0 })
        {
            var dismiss = FindDismiss(page);
            if (dismiss is not null)
                dismiss.SendClicked();
            else
                _ = page.Navigation.PopModalAsync();
            _userMoved = true;
            return true;
        }
        if (page.Navigation?.NavigationStack is { Count: > 1 })
        {
            // Finish dispatching the controller event before native views are
            // detached. Repeated B presses must not start overlapping pops.
            _goingBack = true;
            page.Dispatcher.Dispatch(async () =>
            {
                try
                {
                    if (IsVisiblePage(page)) await page.Navigation.PopAsync();
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Back navigation: {ex}"); }
                finally { _goingBack = false; }
            });
            return true;
        }
        return false;
    }

    public static void SyncVisible()
    {
        var page = VisiblePage();
        if (page is null)
            return;
        if (!ReferenceEquals(_page, page))
            Adopt(page);
    }

    static void Bind(Window window)
    {
        if (window.Page is not Page root)
            return;
        if (root is NavigationPage navigation)
        {
            if (!ReferenceEquals(_navigation, navigation))
            {
                if (_navigation is not null)
                {
                    _navigation.Pushed -= OnNavigated;
                    _navigation.Popped -= OnNavigated;
                    _navigation.PoppedToRoot -= OnNavigated;
                }
                _navigation = navigation;
                navigation.Pushed += OnNavigated;
                navigation.Popped += OnNavigated;
                navigation.PoppedToRoot += OnNavigated;
            }
            Adopt(Descend(navigation));
            return;
        }
        Adopt(Descend(root));
    }

    static void OnNavigated(object? sender, NavigationEventArgs e)
    {
        if (_navigation is not null)
            Adopt(Descend(_navigation));
    }

    static Page? VisiblePage()
    {
        var application = Application.Current;
        if (application is null)
            return null;
        foreach (var window in application.Windows)
        {
            if (window.Page is Page root)
                return Descend(root);
        }
        return null;
    }

    internal static bool IsVisiblePage(Page page) => ReferenceEquals(VisiblePage(), page);

    static Page Descend(Page page)
    {
        for (var guard = 0; page is NavigationPage navigation && navigation.CurrentPage is Page current && !ReferenceEquals(current, page) && guard < 8; guard++)
            page = current;
        var modal = page.Navigation?.ModalStack.LastOrDefault();
        if (modal is not null && !ReferenceEquals(modal, page))
            page = modal;
        return page;
    }

    static void Adopt(Page page)
    {
        if (ReferenceEquals(_page, page))
            return;
        DetachPage();
        _page = page;
        _userMoved = false;
        _focusIndex = -1;
        _targets = new List<FocusTarget>();
        Watch(page);
        if (page.ToolbarItems is INotifyCollectionChanged toolbar)
        {
            _toolbar = toolbar;
            toolbar.CollectionChanged += OnToolbarChanged;
        }
        page.Appearing += OnPageAppearing;
        if (page.IsLoaded)
            ScheduleInitialFocus(page);
    }

    static void DetachPage()
    {
        if (_page is null)
            return;
        if(!Memories.TryGetValue(_page,out var saved)||!saved.Pinned)Remember(_page,Capture(_page));
        _nextReveal = null;
        foreach (var scroll in Scrolls(_page)) scroll.AbortAnimation("ControllerScroll");
        ClearHighlight();
        _page.Appearing -= OnPageAppearing;
        if (_toolbar is not null)
        {
            _toolbar.CollectionChanged -= OnToolbarChanged;
            _toolbar = null;
        }
        foreach (var element in _watched)
        {
            element.ChildAdded -= OnChildAdded;
            element.ChildRemoved -= OnChildRemoved;
        }
        _watched.Clear();
        _targets = new List<FocusTarget>();
        _focusIndex = -1;
        _retargetQueued = false;
        _page = null;
    }

    static void OnPageAppearing(object? sender, EventArgs e)
    {
        if (sender is Page page)
            ScheduleInitialFocus(page);
    }

    public static void CompleteBoot()
    {
        var page = _page;
        if (page is null)
            return;
        if (page.Dispatcher.IsDispatchRequired)
        {
            ScheduleInitialFocus(page);
            return;
        }
        if (!ReferenceEquals(_page, page) || _userMoved || BootSequence.IsRunning)
            return;
        FocusFirst();
    }
    internal static void PrepareBootReveal()
    {
        if(!BootSequence.IsRunning||_page is not HomePage||_userMoved)return;
        FocusFirst();RevealLatest();
    }

    static void ScheduleInitialFocus(Page page)
    {
        page.Dispatcher.Dispatch(() =>
        {
            if (!ReferenceEquals(_page, page) || _userMoved || BootSequence.IsRunning)
                return;
            if(Memories.TryGetValue(page,out var memory)&&Restore(page,memory))return;
            FocusFirst(reveal: page is not CollectionBrowserPage { IsSeriesDetail: true });
        });
    }

    static void OnToolbarChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRetarget();

    static void OnChildAdded(object? sender, ElementEventArgs e) => Watch(e.Element);

    static void OnChildRemoved(object? sender, ElementEventArgs e)
    {
        Unwatch(e.Element);
        QueueRetarget();
    }

    static void QueueRetarget()
    {
        if (_retargetQueued || _page is null)
            return;
        _retargetQueued = true;
        var page = _page;
        page.Dispatcher.Dispatch(() =>
        {
            _retargetQueued = false;
            if (ReferenceEquals(_page, page))
                EnsureFocusAlive();
        });
    }

    static void Watch(Element element)
    {
        if (!_watched.Add(element))
            return;
        element.ChildAdded += OnChildAdded;
        element.ChildRemoved += OnChildRemoved;
        foreach (var child in Children(element))
            Watch(child);
    }

    static void Unwatch(Element element)
    {
        if (!_watched.Remove(element))
            return;
        element.ChildAdded -= OnChildAdded;
        element.ChildRemoved -= OnChildRemoved;
        foreach (var child in Children(element))
            Unwatch(child);
    }

    static void FocusFirst(bool reveal = true)
    {
        if (_page is null)
            return;
        var targets = Collect(_page);
        var index = FirstContent(targets);
        if (index < 0)
        {
            ClearHighlight();
            _targets = targets;
            _focusIndex = -1;
            return;
        }
        Apply(index, targets, reveal);
    }

    static void Show(VisualElement element)
    {
        if (_page is null)
            return;
        var targets = Collect(_page);
        var index = targets.FindIndex(target => target is ViewFocus view && ReferenceEquals(view.Element, element));
        if (index >= 0)
            Apply(index, targets);
    }

    static void PlaceOn(VisualElement element)
    {
        if (_page is null)
            return;
        var targets = Collect(_page);
        var index = targets.FindIndex(target => target is ViewFocus view && ReferenceEquals(view.Element, element));
        if (index < 0)
            return;
        _targets = targets;
        _focusIndex = index;
    }

    static bool Step(int direction)
    {
        if (_page is null)
            return false;
        var targets = Collect(_page);
        if (targets.Count == 0)
        {
            ClearHighlight();
            _targets = targets;
            _focusIndex = -1;
            return false;
        }
        int index;
        if (_focusIndex < 0 || _focusIndex >= _targets.Count || !targets.Exists(target => target.Same(_targets[_focusIndex])))
        {
            index = direction > 0 ? FirstContent(targets) : targets.Count - 1;
            if (index < 0)
                index = 0;
        }
        else
        {
            var current = targets.FindIndex(target => target.Same(_targets[_focusIndex]));
            index = current + (direction > 0 ? 1 : -1);
            if (_page is CollectionBrowserPage { IsSeriesDetail: true } && (index < 0 || index >= targets.Count))
                return true;
            if (index < 0)
                index = targets.Count - 1;
            else if (index >= targets.Count)
                index = 0;
        }
        Apply(index, targets);
        return true;
    }

    // Rebuilt rows drop their old buttons. Move the highlight to a control that is still on the page.
    static void EnsureFocusAlive()
    {
        if (_page is null)
            return;
        var targets = Collect(_page);
        if (_focusIndex < 0 || _focusIndex >= _targets.Count)
        {
            _targets = targets;
            _focusIndex = -1;
            return;
        }
        var current = _targets[_focusIndex];
        var still = targets.FindIndex(target => target.Same(current));
        if (still >= 0)
        {
            _targets = targets;
            _focusIndex = still;
            return;
        }
        if(current.View?.AutomationId is { Length:>0 } key)
        {
            int replacement=targets.FindIndex(t=>t.View?.AutomationId==key);
            if(replacement>=0){Apply(replacement,targets,reveal:false);return;}
        }
        if (!_userMoved)
        {
            FocusFirst(reveal: _page is not CollectionBrowserPage { IsSeriesDetail: true });
            return;
        }
        var match = NearestSurvivor(targets, viewsOnly: true) ?? NearestSurvivor(targets, viewsOnly: false);
        if (match is int index)
        {
            Apply(index, targets);
            return;
        }
        ClearHighlight();
        _targets = targets;
        _focusIndex = -1;
    }

    static int? NearestSurvivor(List<FocusTarget> targets, bool viewsOnly)
    {
        var previous = _targets;
        var oldIndex = _focusIndex;
        int? best = null;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < previous.Count; i++)
        {
            if (i == oldIndex)
                continue;
            if (viewsOnly && previous[i] is not ViewFocus and not ConsoleTarget)
                continue;
            var candidate = targets.FindIndex(target => target.Same(previous[i]));
            if (candidate < 0)
                continue;
            var distance = Math.Abs(i - oldIndex);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best;
    }

    static int FirstContent(List<FocusTarget> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i] is ConsoleTarget console && console.PrefersInitial)
                return i;
        }
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i] is ViewFocus or ConsoleTarget)
                return i;
        }
        return targets.Count > 0 ? 0 : -1;
    }

    static void Apply(int index, List<FocusTarget> targets,bool reveal=true)
    {
        if ((uint)index >= (uint)targets.Count)
            return;
        var next = targets[index];
        _targets = targets;
        _focusIndex = index;
        if (_highlighted is not null && _highlighted.Same(next))
        {
            if (reveal&&next.View is VisualElement shown)
                Reveal(shown);
            return;
        }
        ClearHighlight();
        next.Highlight();
        _highlighted = next;
        if (reveal&&next.View is VisualElement view)
            Reveal(view);
    }

    static void ClearHighlight()
    {
        _highlighted?.Restore();
        _highlighted = null;
    }

    static List<FocusTarget> Collect(Page page)
    {
        var fresh = new List<FocusTarget>();
        var seen = new HashSet<Element>();
        Gather(page, fresh, seen);
        foreach (var item in page.ToolbarItems)
        {
            if (item.IsEnabled)
                fresh.Add(new ToolbarFocus(item));
        }
        for (var i = 0; i < fresh.Count; i++)
        {
            if (_highlighted is not null && _highlighted.Same(fresh[i]))
            {
                fresh[i] = _highlighted;
                continue;
            }
            foreach (var existing in _targets)
            {
                if (existing.Same(fresh[i]))
                {
                    fresh[i] = existing;
                    break;
                }
            }
        }
        return fresh;
    }

    static void Gather(Element element, List<FocusTarget> into, HashSet<Element> seen)
    {
        foreach (var child in Children(element))
        {
            if (!seen.Add(child))
                continue;
            if (child is VisualElement visual && !visual.IsVisible)
                continue;
            if (child is IConsoleFocus focus)
            {
                if (focus.FocusElement.IsEnabled)
                    into.Add(new ConsoleTarget(focus));
                continue;
            }
            if (child is VisualElement target && target.IsEnabled && target is Button or ImageButton or Entry or Editor or Picker)
                into.Add(new ViewFocus(target));
            Gather(child, into, seen);
        }
    }

    static IEnumerable<Element> Children(Element element)
    {
        if (element is ContentPage { Content: View pageContent })
            yield return pageContent;
        // ScrollView does not inherit ContentView, so its child is otherwise invisible to focus.
        if (element is ScrollView { Content: View scrollContent })
            yield return scrollContent;
        // Border is an IContentView, not a ContentView, so folder cards and the settings dialog live here.
        if (element is IContentView content && content.PresentedContent is Element presented)
            yield return presented;
        if (element is Layout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is Element childElement)
                    yield return childElement;
            }
        }
    }

    static InputView? FindEditing(Element element)
    {
        if (element is InputView input && input.IsFocused && input is Entry or Editor)
            return input;
        foreach (var child in Children(element))
        {
            var found = FindEditing(child);
            if (found is not null)
                return found;
        }
        return null;
    }

    static void UnfocusInput(Page page, VisualElement input)
    {
        if (page is HomePage home) home.UnfocusInput(input);
        else
        {
#if ANDROID
            if (page is CollectionBrowserPage { IsSeriesDetail: true } series) series.FocusSeriesScroll();
#endif
            input.Unfocus();
        }
    }

    static Picker? FindFocusedPicker(Element element)
    {
        if (element is Picker picker && picker.IsFocused)
            return picker;
        foreach (var child in Children(element))
        {
            var found = FindFocusedPicker(child);
            if (found is not null)
                return found;
        }
        return null;
    }

    static VisualElement? _nextReveal;
    static bool _revealing;
    static readonly ConditionalWeakTable<ScrollView,DampedMotion> RowMotion=new();

    static void Reveal(VisualElement element)
    {
        _nextReveal = element;
        if (_revealing) return;
        _revealing = true;
        element.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(40), RevealLatest);
    }

    static void RevealLatest()
    {
        _revealing = false;
        var element = _nextReveal;
        _nextReveal = null;
        if (element is null) return;
        bool attached = false;
        for (Element? parent = element; parent is not null; parent = parent.Parent)
            if (ReferenceEquals(parent, _page)) { attached = true; break; }
        if (!attached) return;
        // Native smooth scrolling follows the latest target. Do not wait on an
        // inner shelf's no-op scroll before revealing it in the outer page.
        for (Element? parent = element.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ScrollView scroll) _ = RevealInScrollAsync(scroll, element);
        }
    }

    static async Task RevealInScrollAsync(ScrollView scroll, VisualElement element)
    {
        try
        {
            bool coverFlow=element is RecentMediaScene;
            var home=_page as HomePage;
            bool discoverScroll=home?.IsDiscoverScroll(scroll)==true;
            bool seriesScroll=_page is CollectionBrowserPage { IsSeriesDetail: true };
            if (!discoverScroll && !seriesScroll && (home is null || (!coverFlow && element is not ConsoleFocusHost { LiftOnFocus: true })))
            {
                await scroll.ScrollToAsync(element, ScrollToPosition.MakeVisible, true);
                return;
            }
            // Coordinates exclude this scroll's own offset and include inner scroll offsets.
            double x=0,y=0;
            Element? child=element;
            while (child is VisualElement view && !ReferenceEquals(child,scroll))
            {
                x+=view.X;y+=view.Y;
                child=view.Parent;
                if(child is ScrollView inner && !ReferenceEquals(inner,scroll)) { x-=inner.ScrollX;y-=inner.ScrollY; }
            }
            if(!ReferenceEquals(child,scroll) || element.Height<=0 || scroll.Height<=0) return;
            bool horizontal=scroll.Orientation is ScrollOrientation.Horizontal or ScrollOrientation.Both;
            bool vertical=scroll.Orientation is ScrollOrientation.Vertical or ScrollOrientation.Both;
            double fromX=scroll.ScrollX,fromY=scroll.ScrollY;
            double toX=horizontal?Math.Clamp(x+element.Width/2-scroll.Width/2,0,Math.Max(0,scroll.ContentSize.Width-scroll.Width)):fromX;
            // The artwork sits above its reflection and caption. Centre the
            // actual cover, rather than the bounds of that entire stage.
            double centerY=coverFlow?element.Height*RecentMediaScene.CoverCenterFraction:element.Height/2;
            double targetY=y+centerY-scroll.Height/2;
            // Controls and the first Discover shelf often share the viewport.
            // Keep the current offset if the focus target already fits there.
            if(seriesScroll || (discoverScroll && (!coverFlow || home!.IsFirstDiscoverShelf(element))))
            {
                targetY=Math.Clamp(fromY,y+element.Height-Math.Max(scroll.Height,element.Height),y);
            }
            double toY=vertical?Math.Clamp(targetY,0,Math.Max(0,scroll.ContentSize.Height-scroll.Height)):fromY;
            if(coverFlow&&BootSequence.IsRunning)
            {
                scroll.AbortAnimation("ControllerScroll");
                await scroll.ScrollToAsync(toX,toY,false);return;
            }
            if((coverFlow||discoverScroll||seriesScroll)&&vertical)
            {
                if(RowMotion.TryGetValue(scroll,out var moving)&&scroll.AnimationIsRunning("ControllerScroll"))
                {
                    moving.Target=toY;return;
                }
                if(Math.Abs(toY-fromY)<1) return;
                scroll.AbortAnimation("ControllerScroll");RowMotion.Remove(scroll);
                var spring=new DampedMotion(fromY){Target=toY};RowMotion.Add(scroll,spring);
                var owner=_page;long previous=System.Diagnostics.Stopwatch.GetTimestamp();
                new Animation(progress=>
                {
                    if(!ReferenceEquals(owner,_page)||!scroll.IsLoaded){scroll.AbortAnimation("ControllerScroll");return;}
                    long now=System.Diagnostics.Stopwatch.GetTimestamp();
                    double dt=(now-previous)/(double)System.Diagnostics.Stopwatch.Frequency;previous=now;
                    spring.Step(Math.Min(.05,dt));
                    _=scroll.ScrollToAsync(fromX,spring.Settled?spring.Target:spring.Position,false);
                    if(spring.Settled)scroll.AbortAnimation("ControllerScroll");
                }).Commit(scroll,"ControllerScroll",rate:16,length:1000,
                    repeat:()=>!spring.Settled&&ReferenceEquals(owner,_page));
                return;
            }
            scroll.AbortAnimation("ControllerScroll");
            if(Math.Abs(toX-fromX)<1 && Math.Abs(toY-fromY)<1) return;
            var page=_page;
            new Animation(t=>
            {
                if(ReferenceEquals(page,_page) && scroll.IsLoaded)
                    _=scroll.ScrollToAsync(fromX+(toX-fromX)*t,fromY+(toY-fromY)*t,false);
            },easing:coverFlow?Easing.CubicInOut:Easing.CubicOut)
                .Commit(scroll,"ControllerScroll",length:coverFlow?380u:180u);
        }
        catch (ArgumentException) { } // Target was removed during refresh/navigation.
        catch (InvalidOperationException) { }
    }

    static bool StepSpatial(int direction, bool horizontal)
    {
        if (_page is null)
            return false;
        var targets = Collect(_page);
        if (targets.Count == 0)
        {
            ClearHighlight();
            _targets = targets;
            _focusIndex = -1;
            return false;
        }
        var current = CurrentIndex(targets);
        if (current < 0 || targets[current].View is not VisualElement origin || !TryContentFrame(origin, out var from))
            return Step(direction);
        var next = Neighbor(targets, current, from, direction, horizontal);
        if (next >= 0)
            Apply(next, targets);
        else
        {
            _targets = targets;
            _focusIndex = current;
        }
        return true;
    }

    static int CurrentIndex(List<FocusTarget> targets)
    {
        if (_focusIndex < 0 || _focusIndex >= _targets.Count)
            return -1;
        return targets.FindIndex(target => target.Same(_targets[_focusIndex]));
    }

    static int Neighbor(List<FocusTarget> targets, int current, Rect from, int direction, bool horizontal)
    {
        if(!horizontal)
        {
            var frames=new List<FocusFrame>();
            var discoverControls=_page is HomePage { IsDiscover:true } && targets[current].View?.Parent is Grid or FlexLayout
                ? targets[current].View?.Parent : null;
            for(int i=0;i<targets.Count;i++)
            {
                if(targets[i].View is not VisualElement view||!TryContentFrame(view,out var frame))continue;
                // Search, pickers, and buttons can have different heights on the same row.
                // Left/right reach those siblings. Up/down move past their shared row.
                if(discoverControls is not null&&ReferenceEquals(view.Parent,discoverControls)&&
                    frame.Top<from.Bottom&&frame.Bottom>from.Top)continue;
                frames.Add(new(i,frame.X,frame.Y,frame.Width,frame.Height));
            }
            return VerticalFocus.Next(new(current,from.X,from.Y,from.Width,from.Height),frames,direction);
        }
        var best = -1;
        var bestScore = double.MaxValue;
        var wrap = -1;
        var wrapScore = direction > 0 ? double.MaxValue : double.MinValue;
        var band = Math.Max(from.Height, 28) * 0.9;
        for (var i = 0; i < targets.Count; i++)
        {
            if (i == current || targets[i].View is not VisualElement view || !TryContentFrame(view, out var rect))
                continue;
            var dx = rect.Center.X - from.Center.X;
            var dy = rect.Center.Y - from.Center.Y;
            if (horizontal)
            {
                if (Math.Abs(dy) > band)
                    continue;
                if (direction > 0 && dx > 6)
                {
                    var score = dx + Math.Abs(dy) * 3;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
                else if (direction < 0 && dx < -6)
                {
                    var score = -dx + Math.Abs(dy) * 3;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
                if (direction > 0 && rect.Center.X < wrapScore)
                {
                    wrapScore = rect.Center.X;
                    wrap = i;
                }
                else if (direction < 0 && rect.Center.X > wrapScore)
                {
                    wrapScore = rect.Center.X;
                    wrap = i;
                }
            }
            else
            {
                if (direction > 0 && dy > 6)
                {
                    var score = dy + Math.Abs(dx) * 1.8;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
                else if (direction < 0 && dy < -6)
                {
                    var score = -dy + Math.Abs(dx) * 1.8;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
                if (direction > 0 && rect.Center.Y < wrapScore)
                {
                    wrapScore = rect.Center.Y;
                    wrap = i;
                }
                else if (direction < 0 && rect.Center.Y > wrapScore)
                {
                    wrapScore = rect.Center.Y;
                    wrap = i;
                }
            }
        }
        return best >= 0 ? best : wrap;
    }

    static bool TryContentFrame(VisualElement element, out Rect frame)
    {
        frame = Rect.Zero;
        if (element.Width <= 1 || element.Height <= 1 || double.IsNaN(element.X) || double.IsNaN(element.Y))
            return false;
        double x = element.X;
        double y = element.Y;
        var parent = element.Parent as VisualElement;
        while (parent is not null)
        {
            if (!double.IsNaN(parent.X))
                x += parent.X;
            if (!double.IsNaN(parent.Y))
                y += parent.Y;
            parent = parent.Parent as VisualElement;
        }
        frame = new Rect(x, y, element.Width, element.Height);
        return true;
    }

    static Button? FindDismiss(Element element)
    {
        if (element is Button button && IsDismiss(button.Text))
            return button;
        foreach (var child in Children(element))
        {
            var found = FindDismiss(child);
            if (found is not null)
                return found;
        }
        return null;
    }

    static bool IsDismiss(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var value = text.Trim();
        if (value.StartsWith(ToolbarMarker, StringComparison.Ordinal))
            value = value[ToolbarMarker.Length..];
        return value is "Close" or "OK" or "Cancel" or "Done";
    }

    abstract class FocusTarget
    {
        public virtual VisualElement? View => null;
        public abstract bool Same(FocusTarget other);
        public abstract void Highlight();
        public abstract void Restore();
        public abstract bool Activate();
    }

    sealed class ViewFocus : FocusTarget
    {
        Color? _background;
        Color? _text;
        Color? _placeholder;
        Color? _border;
        Brush? _frameStroke;
        double _borderWidth;
        double _frameWidth;
        bool _saved;
        bool _hasText;
        bool _hasPlaceholder;
        bool _hasBorder;
        bool _hasFrame;

        public ViewFocus(VisualElement element) => Element = element;

        public VisualElement Element { get; }
        public override VisualElement View => Element;

        public override bool Same(FocusTarget other) => other is ViewFocus view && ReferenceEquals(view.Element, Element);

        public override void Highlight()
        {
            if (_saved)
                return;
            _saved = true;
            _background = Element.BackgroundColor;
            if (Element is Button button)
            {
                Element.BackgroundColor = Palette.Accent;
                _hasBorder = true;
                _border = button.BorderColor;
                _borderWidth = button.BorderWidth;
                _hasText = true;
                _text = button.TextColor;
                button.BorderColor = Palette.Accent;
                button.BorderWidth = Math.Max(1, button.BorderWidth);
                button.TextColor = Palette.Background;
            }
            else if (Element is ImageButton image)
            {
                Element.BackgroundColor = Palette.Accent;
                _hasBorder = true;
                _border = image.BorderColor;
                _borderWidth = image.BorderWidth;
                image.BorderColor = Palette.Accent;
                image.BorderWidth = Math.Max(1, image.BorderWidth);
            }
            else if (Element is InputView input)
            {
                _hasText = true;
                _text = input.TextColor;
                _hasPlaceholder = true;
                _placeholder = input.PlaceholderColor;
                if (input.Parent is Border frame)
                {
                    _hasFrame = true;
                    _frameStroke = frame.Stroke;
                    _frameWidth = frame.StrokeThickness;
                    frame.Stroke = new SolidColorBrush(Palette.Accent);
                    frame.StrokeThickness = Math.Max(frame.StrokeThickness, Chrome.Dp(1));
                    input.TextColor = Palette.Accent;
                    input.PlaceholderColor = Palette.Accent;
                }
                else
                {
                    Element.BackgroundColor = Palette.Accent;
                    input.TextColor = Palette.Background;
                    input.PlaceholderColor = Palette.Muted;
                }
            }
            else if (Element is Picker picker)
            {
                _hasText = true;
                _text = picker.TextColor;
                _hasPlaceholder = true;
                _placeholder = picker.TitleColor;
                if (picker.Parent is Border frame)
                {
                    _hasFrame = true;
                    _frameStroke = frame.Stroke;
                    _frameWidth = frame.StrokeThickness;
                    frame.Stroke = new SolidColorBrush(Palette.Accent);
                    frame.StrokeThickness = Math.Max(frame.StrokeThickness, Chrome.Dp(1));
                }
                picker.TextColor = Palette.Accent;
                picker.TitleColor = Palette.Accent;
            }
            else
            {
                Element.BackgroundColor = Palette.Accent;
            }
        }

        public override void Restore()
        {
            if (!_saved)
                return;
            _saved = false;
            Element.BackgroundColor = _background;
            if (Element is Button button && _hasBorder)
            {
                button.BorderColor = _border;
                button.BorderWidth = _borderWidth;
                button.TextColor = _text;
            }
            else if (Element is ImageButton image && _hasBorder)
            {
                image.BorderColor = _border;
                image.BorderWidth = _borderWidth;
            }
            else if (Element is InputView input && _hasText)
            {
                input.TextColor = _text;
                if (_hasPlaceholder)
                    input.PlaceholderColor = _placeholder;
                if (_hasFrame && input.Parent is Border frame)
                {
                    frame.Stroke = _frameStroke;
                    frame.StrokeThickness = _frameWidth;
                }
            }
            else if (Element is Picker picker && _hasText)
            {
                picker.TextColor = _text;
                if (_hasPlaceholder)
                    picker.TitleColor = _placeholder;
                if (_hasFrame && picker.Parent is Border frame)
                {
                    frame.Stroke = _frameStroke;
                    frame.StrokeThickness = _frameWidth;
                }
            }
        }

        public override bool Activate()
        {
            if (!Element.IsEnabled)
                return false;
            switch (Element)
            {
                case Button button:
                    button.SendClicked();
                    return true;
                case ImageButton image:
                    image.SendClicked();
                    return true;
                case InputView input:
                    if (!input.IsFocused)
                        input.Focus();
                    return true;
                case Picker picker:
                    if (picker.Items.Count == 0)
                        return true;
                    var next = picker.SelectedIndex + 1;
                    if (next < 0 || next >= picker.Items.Count)
                        next = 0;
                    picker.SelectedIndex = next;
                    return true;
                default:
                    return false;
            }
        }
    }

    sealed class ToolbarFocus : FocusTarget
    {
        string? _original;
        bool _saved;

        public ToolbarFocus(ToolbarItem item) => Item = item;

        public ToolbarItem Item { get; }

        public override bool Same(FocusTarget other) => other is ToolbarFocus toolbar && ReferenceEquals(toolbar.Item, Item);

        public override void Highlight()
        {
            if (_saved)
                return;
            _saved = true;
            _original = Item.Text;
            if (Item.Text?.StartsWith(ToolbarMarker, StringComparison.Ordinal) != true)
                Item.Text = ToolbarMarker + Item.Text;
        }

        public override void Restore()
        {
            if (!_saved)
                return;
            _saved = false;
            Item.Text = _original;
        }

        public override bool Activate()
        {
            if (!Item.IsEnabled)
                return false;
            ((IMenuItemController)Item).Activate();
            return true;
        }
    }

    sealed class ConsoleTarget : FocusTarget
    {
        public ConsoleTarget(IConsoleFocus host) => Host = host;

        public IConsoleFocus Host { get; }

        public bool PrefersInitial => Host.PrefersInitialFocus;

        public override VisualElement? View => Host.FocusElement;

        public override bool Same(FocusTarget other) => other is ConsoleTarget console && ReferenceEquals(console.Host, Host);

        public override void Highlight() => Host.SetControllerFocus(true);

        public override void Restore() => Host.SetControllerFocus(false);

        public override bool Activate()
        {
            if (!Host.FocusElement.IsEnabled)
                return false;
            return Host.Invoke();
        }
    }
}
