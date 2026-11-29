using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Collections.Specialized;
using System.Diagnostics;
using DatabaseMigrator.Core.Services;
using DatabaseMigrator.ViewModels;
using DatabaseMigrator.Core.Models;
using System.Reactive;
using System;
using System.IO;
using System.Threading.Tasks;
using ReactiveUI;
using System.Reactive.Linq;

namespace DatabaseMigrator.Views;

    public partial class MainWindow : Window
    {
        private MainWindowViewModel? _vm;
        private bool _allowClose = false;

    private static void Log(string message) => DatabaseMigrator.Core.Services.LoggerService.Log(message);

    private static string BaseTitle => $"Database Migrator {AppVersion.Current}";

    public MainWindow()
    {
        InitializeComponent();
        Title = BaseTitle; // the XAML has the bare name: the version is there from the first frame, not only once InitializeViewModel has run
        // Off unless the runtime settings say otherwise: accepting any certificate switches the verification of the server off.
        bool trustByDefault = RuntimeOptionsProvider.Current.Security.TrustServerCertificateByDefault;
        SourceTrustServerCertificateCheckBox.IsChecked = trustByDefault;
        TargetTrustServerCertificateCheckBox.IsChecked = trustByDefault;
        TrustWarningBanner.IsVisible = trustByDefault;
        Loaded += OnWindowLoaded;
        Opened += OnOpened; // here, not in InitializeViewModel: that runs after Loaded, when Opened has already been raised
    }

    private void OnTrustCheckboxToggled(object? sender, RoutedEventArgs e)
    {
        TrustWarningBanner.IsVisible = SourceTrustServerCertificateCheckBox.IsChecked == true || TargetTrustServerCertificateCheckBox.IsChecked == true;
    }

    private async void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        await Task.Yield(); // cede il controllo → la finestra viene renderizzata prima dell'init
        InitializeViewModel();
    }

    private void InitializeViewModel()
    {
        try
        {
            _vm = new MainWindowViewModel();
            Log($"{BaseTitle} started");
            DataContext = _vm;
            _vm.TruncateFailedPromptHandlerAsync = ShowTruncateFailedDialogAsync;
            
            // Bind ViewModel properties to UI
            StatusTextBlock.Bind(TextBlock.TextProperty, new Binding("StatusMessage") { Source = _vm });
            StatusBarTextBlock.Bind(TextBlock.TextProperty, new Binding("StatusMessage") { Source = _vm });
            ErrorTextBlock.Bind(TextBlock.TextProperty, new Binding("ErrorMessage") { Source = _vm });
            ProgressBar.Bind(ProgressBar.ValueProperty, new Binding("ProgressPercentage") { Source = _vm });
            ProgressTextBlock.Bind(TextBlock.TextProperty, new Binding("ProgressText") { Source = _vm });
            
            TablesTab.Bind(IsEnabledProperty, new Binding("IsConnected") { Source = _vm });
            MigrationTab.Bind(IsEnabledProperty, new Binding("IsConnected") { Source = _vm });
            ScriptTab.Bind(IsEnabledProperty, new Binding("IsConnected") { Source = _vm });
            
            // Bind StartMigrationButton IsEnabled based on connection and migration state
            StartMigrationButton.Bind(IsEnabledProperty, 
                new Binding { Source = _vm, Path = "IsConnected" });
            
            // Subscribe to IsMigrating changes to update button state
            _vm.WhenAnyValue(vm => vm.IsMigrating)
                .Subscribe(isMigrating =>
                {
                    StartMigrationButton.IsEnabled = _vm.IsConnected && !isMigrating;
                    ConnectButton.IsEnabled = !isMigrating;
                    LoadConfigMenuItem.IsEnabled = !isMigrating;
                    ModeSchemaAndData.IsEnabled = ModeSchemaOnly.IsEnabled = ModeDataOnly.IsEnabled = !isMigrating;
                });

            // Once the connection is gone the tab on screen must be the Connections one: a disabled TabItem does not disable
            // the content already shown, so the Script tab would keep working on the previous source.
            _vm.WhenAnyValue(vm => vm.IsConnected)
                .Where(connected => !connected)
                .Subscribe(_ => MainTabControl.SelectedIndex = 0);
            
            // Bind Tables Lists - use FilteredTables for search functionality
            SourceTablesListBox.Bind(ItemsControl.ItemsSourceProperty, new Binding("FilteredTables") { Source = _vm });
            TargetTablesListBox.Bind(ItemsControl.ItemsSourceProperty, new Binding("FilteredTargetTables") { Source = _vm });
            
            // Bind search box
            TableSearchTextBox.Bind(TextBox.TextProperty, new Binding("TableSearchFilter") { Source = _vm, Mode = BindingMode.TwoWay });
            
            // Wire up search clear button
            ClearSearchButton.Click += (s, e) =>
            {
                _vm.TableSearchFilter = "";
            };
            
            // Wire up refresh button with Click (avoids ReactiveCommand threading crash)
            RefreshSourceButton.IsEnabled = _vm.IsConnected && !_vm.IsMigrating;
            RefreshSourceButton.Click += OnRefreshClicked;
            _vm.WhenAnyValue(vm => vm.IsConnected, vm => vm.IsMigrating, (c, m) => c && !m)
                .Subscribe(canRefresh => Avalonia.Threading.Dispatcher.UIThread.Post(() => RefreshSourceButton.IsEnabled = canRefresh));
            
            // Bind statistics
            SourceCountTextBlock.Bind(TextBlock.TextProperty, new Binding("Tables.Count") { Source = _vm, StringFormat = "📋 Tabelle sorgente: {0}" });
            SelectedCountTextBlock.Bind(TextBlock.TextProperty, new Binding("SelectedTablesCount") { Source = _vm, StringFormat = "✓ Tabelle selezionate: {0}" });
            TargetCountTextBlock.Bind(TextBlock.TextProperty, new Binding("FilteredTargetTables.Count") { Source = _vm, StringFormat = "📋 Tabelle visualizzate: {0}" });
            TotalRowsTextBlock.Bind(TextBlock.TextProperty, new Binding("TotalRowsToMigrate") { Source = _vm, StringFormat = "📊 Righe totali da migrare: {0}" });
            
            // Wire up button clicks
            ConnectButton.Click += OnConnectClicked;
            StartMigrationButton.Click += (s, e) => 
            {
                if (_vm != null && _vm.IsConnected && !_vm.IsMigrating)
                {
                    _vm.StartMigrationCommand.Execute(Unit.Default).Subscribe();
                }
            };
            
            // Wire up menu items
            SaveConfigMenuItem.Click += OnSaveConfigurationClicked;
            LoadConfigMenuItem.Click += OnLoadConfigurationClicked;
            ExitMenuItem.Click += (s, e) => Close();
            AboutMenuItem.Click += (s, e) => ShowAbout();

            // ── Theme menu (Modifica → Tema) ──────────────────────────────
            ThemeSystemMenuItem.Click += (s, e) => SetTheme(ThemePreference.System);
            ThemeLightMenuItem.Click += (s, e) => SetTheme(ThemePreference.Light);
            ThemeDarkMenuItem.Click += (s, e) => SetTheme(ThemePreference.Dark);
            SyncThemeMenu(ThemeManager.Load());

            // ── Tab "Genera Script" ───────────────────────────────────────
            ScriptLoadObjectsButton.Click += OnScriptLoadObjectsClicked;
            ScriptGenerateButton.Click += OnScriptGenerateClicked;
            ScriptSelectAllButton.Click += (s, e) => _vm?.ScriptGeneration.SelectAll();
            ScriptDeselectAllButton.Click += (s, e) => _vm?.ScriptGeneration.DeselectAll();
            _vm.ScriptGeneration.ConfirmHiddenSelectionAsync = ShowHiddenSelectionConfirmDialogAsync;
            _vm.ConfirmHiddenTablesAsync = ShowHiddenTablesMigrationConfirmDialogAsync;
            ScriptDialectCombo.SelectionChanged += OnScriptDialectChanged;
            ScriptTypeFilterCombo.SelectionChanged += OnScriptTypeFilterChanged;

            // ── Connection status indicators ─────────────────────────────
            SourceStatusTextBlock.Bind(TextBlock.TextProperty,
                new Binding("SourceStatusText") { Source = _vm });
            SourceStatusTextBlock.Bind(TextBlock.ForegroundProperty,
                new Binding("SourceStatusBrush") { Source = _vm });
            TargetStatusTextBlock.Bind(TextBlock.TextProperty,
                new Binding("TargetStatusText") { Source = _vm });
            TargetStatusTextBlock.Bind(TextBlock.ForegroundProperty,
                new Binding("TargetStatusBrush") { Source = _vm });

            // ── Status bar connection info ────────────────────────────────
            StatusBarConnectionInfo.Bind(TextBlock.TextProperty,
                new Binding("ConnectionSummary") { Source = _vm });

            // ── Error box visibility ──────────────────────────────────────
            ErrorBorder.Bind(IsVisibleProperty,
                new Binding("ErrorMessage") { Source = _vm, Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty });

            // ── Window title update on connect ────────────────────────────
            _vm.WhenAnyValue(vm => vm.IsConnected).Subscribe(connected =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (connected
                        && _vm.SourceConnection?.ConnectionInfo != null
                        && _vm.TargetConnection?.ConnectionInfo != null)
                    {
                        var src = _vm.SourceConnection.ConnectionInfo;
                        var tgt = _vm.TargetConnection.ConnectionInfo;
                        Title = $"{BaseTitle} — {src.DatabaseType}@{src.Server}  →  {tgt.DatabaseType}@{tgt.Server}";

                        // Allinea il dialetto di default del tab "Genera Script" al database sorgente.
                        ScriptDialectCombo.SelectedIndex = DialectToComboIndex(src.DatabaseType);
                    }
                    else
                    {
                        Title = BaseTitle;
                    }
                });
            });

            // ── Password visibility toggles ───────────────────────────────
            SourcePasswordToggle.Click += (s, e) =>
                SourcePasswordTextBox.PasswordChar = SourcePasswordTextBox.PasswordChar == default ? '•' : default;
            TargetPasswordToggle.Click += (s, e) =>
                TargetPasswordTextBox.PasswordChar = TargetPasswordTextBox.PasswordChar == default ? '•' : default;

            // ── Tab badges ────────────────────────────────────────────────
            _vm.WhenAnyValue(vm => vm.LogErrorCount).Subscribe(count =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    LogErrorBadge.IsVisible = count > 0;
                    LogErrorBadgeText.Text = count > 9 ? "9+" : count.ToString();
                });
            });

            _vm.WhenAnyValue(vm => vm.SelectedTablesCount).Subscribe(n =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    TablesSelectedBadge.IsVisible = n > 0;
                    TablesSelectedBadge.Text = $"({n})";
                });
            });

            // ── Log tab ──────────────────────────────────────────────────
            LogListBox.Bind(ItemsControl.ItemsSourceProperty,
                new Binding("FilteredLogEntries") { Source = _vm });

            LogCountTextBlock.Bind(TextBlock.TextProperty,
                new Binding("FilteredLogEntries.Count") { Source = _vm, StringFormat = "{0} voci" });

            FilterErrorsCheckBox.Bind(CheckBox.IsCheckedProperty,
                new Binding("ShowOnlyErrors") { Source = _vm, Mode = BindingMode.TwoWay });

            FollowLogToggle.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding("FollowLog") { Source = _vm, Mode = BindingMode.TwoWay });
            FollowLogToggle.IsCheckedChanged += (s, e) =>
            {
                if (FollowLogToggle.IsChecked == true)
                    ScrollLogToEndLater(); // switched on again: go to the last line now, without waiting for a new one
            };
            // The list of a tab that is not shown is not in the tree, so the scrolls the lines asked for while it was hidden did
            // nothing: when the tab is opened, follow means being at the last line.
            LogListBox.AttachedToVisualTree += (s, e) => ScrollLogToEndLater();

            ClearLogButton.Click += (s, e) =>
                _vm?.ClearLogCommand.Execute(System.Reactive.Unit.Default).Subscribe();

            CopyLogButton.Click += async (s, e) =>
            {
                if (_vm == null) return;
                var lines = new System.Text.StringBuilder();
                foreach (var logEntry in _vm.FilteredLogEntries)
                    lines.AppendLine($"{logEntry.FormattedTime} {logEntry.LevelTag} {logEntry.Message}");
                if (Clipboard != null)
                    await Clipboard.SetTextAsync(lines.ToString());
            };

            OpenLogFileButton.Click += (s, e) =>
            {
                var path = LoggerService.GetLogPath();
                if (File.Exists(path))
                {
                    try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                    catch (Exception ex) { Log($"[OpenLogFileButton] Failed to open log file: {ex.Message}"); }
                }
            };

            // Auto-scroll: scroll to bottom when new entries arrive
            _vm.FilteredLogEntries.CollectionChanged += OnLogEntriesChanged;
            
            // Initialize migration mode before wiring event handlers to avoid race condition
            if (ModeSchemaAndData.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaAndData);
            }
            else if (ModeSchemaOnly.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaOnly);
            }
            else if (ModeDataOnly.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.DataOnly);
            }
            else
            {
                // Default to SchemaAndData if no mode is checked
                ModeSchemaAndData.IsChecked = true;
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaAndData);
            }

            // Wire up migration mode radio buttons after initial mode is set
            ModeSchemaAndData.IsCheckedChanged += OnMigrationModeChanged;
            ModeSchemaOnly.IsCheckedChanged += OnMigrationModeChanged;
            ModeDataOnly.IsCheckedChanged += OnMigrationModeChanged;
            
            // Wire up window closing event
            Closing += OnWindowClosing;
        }
        catch (Exception ex)
        {
            Log($"Init error: {ex}");
            throw;
        }
    }

    // 1400x900 are device-independent units: at 125% or more they are taller than many screens, and CenterScreen then centres a frame
    // that does not fit, with the title bar (close, maximise, minimise) above the top edge. Once open, the screen and the real
    // thickness of the frame are known: shrink to that screen's work area and centre again.
    private void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            // Started maximised (a shortcut set to "Run: Maximized"): the client already fills the work area, and writing a size and
            // a position to it would only push it about 9 pixels off.
            if (WindowState != WindowState.Normal) return;

            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null) return;

            var frame = FrameSize ?? ClientSize;
            var chrome = new Size(frame.Width - ClientSize.Width, frame.Height - ClientSize.Height);
            if (WindowFit.Compute(screen.WorkingArea, screen.Scaling, ClientSize, chrome) is not { } fit) return;

            Log($"[OnOpened] Window {ClientSize.Width:0}x{ClientSize.Height:0} does not fit the work area {screen.WorkingArea.Width}x{screen.WorkingArea.Height} at {screen.Scaling:P0}: resized to {fit.Client.Width:0}x{fit.Client.Height:0}");
            Width = fit.Client.Width;
            Height = fit.Client.Height;
            Position = fit.Position;
        }
        catch (Exception ex)
        {
            Log($"[OnOpened] Could not fit the window to the screen: {ex.Message}");
        }
    }

    private void OnLogEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // "Segui" off: the list stays where the user left it, so an older line can be read while the log keeps growing.
        if (e.Action != NotifyCollectionChangedAction.Add || _vm?.FollowLog != true) return;
        ScrollLogToEndLater();
    }

    private bool _logScrollPending;

    private void ScrollLogToEndLater()
    {
        // One scroll for however many lines arrive together, and decided when it runs: lines that came in a burst used to queue
        // one scroll each, and those still queued moved the list after "Segui" had been switched off.
        if (_logScrollPending) return;
        _logScrollPending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _logScrollPending = false;
            if (_vm?.FollowLog != true) return;
            try
            {
                // ScrollIntoView, not the last item's container: the list is virtualized and that container does not exist
                // until the item is scrolled near, so asking for it scrolled nothing once the log was long.
                var count = LogListBox.ItemCount;
                if (count > 0)
                    LogListBox.ScrollIntoView(count - 1);
            }
            catch { /* Ignore scroll errors */ }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose && _vm != null && _vm.IsMigrating)
        {
            Log("[OnWindowClosing] Migration in progress, showing confirmation dialog");
            e.Cancel = true;
            
            var result = await ShowMigrationConfirmationDialog();
            
            if (result)
            {
                Log("[OnWindowClosing] User confirmed to close the app during migration");
                _allowClose = true;
                Close();
            }
            else
            {
                Log("[OnWindowClosing] User cancelled close operation");
            }
        }
    }
    
    private async Task<bool> ShowMigrationConfirmationDialog()
    {
        var dialog = new Window
        {
            Title = "⚠️ Migrazione in Corso",
            Width = 400,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };
        
        var stackPanel = new StackPanel
        {
            Margin = new Thickness(20),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Spacing = 15
        };
        
        var messageText = new TextBlock
        {
            Text = "Una migrazione è attualmente in corso.\nSei sicuro di voler chiudere l'applicazione?\n\nI dati potrebbero essere corrotti se interrompi il processo.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14
        };
        
        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        
        var continueButton = new Button
        {
            Content = "Chiudi",
            Width = 120,
            Padding = new Thickness(10, 5),
            Background = Avalonia.Media.Brushes.Red,
            Foreground = Avalonia.Media.Brushes.White,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        
        var cancelButton = new Button
        {
            Content = "Annulla",
            Width = 120,
            Padding = new Thickness(10, 5),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        
        bool userConfirmed = false;
        
        continueButton.Click += (s, e) => 
        {
            userConfirmed = true;
            dialog.Close();
        };
        
        cancelButton.Click += (s, e) =>
        {
            dialog.Close();
        };
        
        buttonPanel.Children.Add(continueButton);
        buttonPanel.Children.Add(cancelButton);
        
        stackPanel.Children.Add(messageText);
        stackPanel.Children.Add(buttonPanel);
        
        dialog.Content = stackPanel;
        
        await dialog.ShowDialog(this);
        
        return userConfirmed;
    }

    private async Task<bool> ShowTruncateFailedDialogAsync(TruncateFailureContext ctx)
    {
        if (ctx is null)
            return false;

        var error = ctx.ErrorMessage ?? "";
        if (error.Length > 700)
            error = error.Substring(0, 700) + "...";

        var dialog = new Window
        {
            Title = "⚠️ Svuotamento tabella fallito",
            Width = 520,
            Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };

        var stackPanel = new StackPanel
        {
            Margin = new Thickness(20),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Spacing = 15
        };

        var messageText = new TextBlock
        {
            Text = $"Impossibile svuotare {ctx.Schema}.{ctx.TableName} prima del caricamento.\n\n" +
                   $"Errore: {error}\n\n" +
                   "Vuoi continuare inserendo comunque i dati, senza svuotare la tabella?",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14
        };

        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        bool userConfirmed = false;

        var continueButton = new Button
        {
            Content = "Continua",
            Width = 140,
            Padding = new Thickness(10, 5),
            Background = Avalonia.Media.Brushes.DodgerBlue,
            Foreground = Avalonia.Media.Brushes.White,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        var cancelButton = new Button
        {
            Content = "Annulla",
            Width = 140,
            Padding = new Thickness(10, 5),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        continueButton.Click += (s, e) =>
        {
            userConfirmed = true;
            dialog.Close();
        };

        cancelButton.Click += (s, e) =>
        {
            dialog.Close();
        };

        buttonPanel.Children.Add(continueButton);
        buttonPanel.Children.Add(cancelButton);

        stackPanel.Children.Add(messageText);
        stackPanel.Children.Add(buttonPanel);

        dialog.Content = stackPanel;

        await dialog.ShowDialog(this);
        return userConfirmed;
    }

    // Avviso mostrato prima di generare lo script quando esistono oggetti selezionati NON
    // visibili con il filtro/ricerca corrente. Ritorna true per includerli, false per annullare.
    private Task<bool> ShowHiddenSelectionConfirmDialogAsync(int totalSelected, int hiddenSelected) =>
        ShowConfirmDialogAsync(
            "⚠️ Oggetti selezionati non visibili",
            $"Oggetti selezionati: {totalSelected} — di cui {hiddenSelected} non visibili " +
            "con il filtro/ricerca attuale.\n\n" +
            "La selezione resta attiva anche sugli oggetti nascosti da un filtro. " +
            "Vuoi includere nello script anche quelli non visibili?",
            height: 260, destructive: false);

    // Avviso mostrato prima di avviare una migrazione quando esistono tabelle selezionate NON visibili con il
    // filtro/ricerca corrente: verrebbero migrate comunque e, se la migrazione include i dati, svuotate sul target.
    private Task<bool> ShowHiddenTablesMigrationConfirmDialogAsync(int totalSelected, int hiddenSelected, bool replacesTargetData) =>
        ShowConfirmDialogAsync(
            "⚠️ Tabelle selezionate non visibili",
            $"Tabelle selezionate: {totalSelected} — di cui {hiddenSelected} non visibili " +
            "con il filtro/ricerca attuale.\n\n" +
            "Le tabelle nascoste da un filtro restano selezionate e verranno migrate anche loro" +
            (replacesTargetData
                ? ": i dati che hanno nel database di destinazione verranno sostituiti " +
                  "(le tabelle vengono svuotate prima del caricamento).\n\n"
                : ".\n\n") +
            "Vuoi includerle nella migrazione?",
            height: 320, destructive: replacesTargetData);

    // Finestra di conferma modale. Se l'azione e' distruttiva il pulsante predefinito (Invio) e' Annulla.
    private async Task<bool> ShowConfirmDialogAsync(string title, string message, int height, bool destructive)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };

        var stackPanel = new StackPanel
        {
            Margin = new Thickness(20),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Spacing = 15
        };

        var messageText = new TextBlock
        {
            Text = message,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14
        };

        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        bool userConfirmed = false;

        var continueButton = new Button
        {
            Content = "Includi e continua",
            Width = 160,
            Padding = new Thickness(10, 5),
            Background = destructive ? Avalonia.Media.Brushes.Firebrick : Avalonia.Media.Brushes.DodgerBlue,
            Foreground = Avalonia.Media.Brushes.White,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsDefault = !destructive
        };

        var cancelButton = new Button
        {
            Content = "Annulla",
            Width = 140,
            Padding = new Thickness(10, 5),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsCancel = true,
            IsDefault = destructive
        };

        continueButton.Click += (s, e) =>
        {
            userConfirmed = true;
            dialog.Close();
        };

        cancelButton.Click += (s, e) =>
        {
            dialog.Close();
        };

        buttonPanel.Children.Add(continueButton);
        buttonPanel.Children.Add(cancelButton);

        stackPanel.Children.Add(messageText);
        stackPanel.Children.Add(buttonPanel);

        dialog.Content = stackPanel;

        await dialog.ShowDialog(this);
        return userConfirmed;
    }

    private async void SelectAllButton_Click(object? sender, RoutedEventArgs e)
    {
        Log("[SelectAllButton_Click] Button clicked!");
        if (_vm != null)
        {
            Log("[SelectAllButton_Click] Calling SelectAllTables...");
            await _vm.SelectAllTablesDirectlyAsync();
            Log("[SelectAllButton_Click] SelectAllTables executed");
        }
        else
        {
            Log("[SelectAllButton_Click] ViewModel is null!");
        }
    }
    
    private async void DeselectAllButton_Click(object? sender, RoutedEventArgs e)
    {
        Log("[DeselectAllButton_Click] Button clicked!");
        if (_vm != null)
        {
            Log("[DeselectAllButton_Click] Calling DeselectAllTables...");
            await _vm.DeselectAllTablesDirectlyAsync();
            Log("[DeselectAllButton_Click] DeselectAllTables executed");
        }
        else
        {
            Log("[DeselectAllButton_Click] ViewModel is null!");
        }
    }

    private async void OnRefreshClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || !_vm.IsConnected || _vm.IsMigrating) return;
        try
        {
            await _vm.RefreshTablesAsync();
        }
        catch (Exception ex)
        {
            Log($"[OnRefreshClicked] Error: {ex}");
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _vm.ErrorMessage = $"Errore: {ex.Message}";
                _vm.StatusMessage = "Errore durante il ricaricamento";
            });
        }
    }

    private bool _isUpdatingMigrationMode;

    private void SetMigrationMode(MigrationMode mode)
    {
        if (_vm == null) return;
        
        _vm.SelectedMigrationMode = mode;
        MigrationModeDescription.Text = mode switch
        {
            MigrationMode.SchemaAndData => "Crea le tabelle nel database di destinazione e copia tutti i dati. Se la tabella esiste già, verranno copiati solo i dati.",
            MigrationMode.SchemaOnly => "Crea solo la struttura delle tabelle nel database di destinazione, senza copiare i dati.",
            MigrationMode.DataOnly => "Copia solo i dati nelle tabelle esistenti. Le tabelle devono già esistere nel database di destinazione.",
            _ => "Crea le tabelle nel database di destinazione e copia tutti i dati. Se la tabella esiste già, verranno copiati solo i dati."
        };
    }

    private void SetTheme(ThemePreference preference)
    {
        ThemeManager.Save(preference);
        ThemeManager.Apply(preference);
        SyncThemeMenu(preference);
    }

    private void SyncThemeMenu(ThemePreference preference)
    {
        ThemeSystemMenuItem.IsChecked = preference == ThemePreference.System;
        ThemeLightMenuItem.IsChecked = preference == ThemePreference.Light;
        ThemeDarkMenuItem.IsChecked = preference == ThemePreference.Dark;
    }

    private void OnMigrationModeChanged(object? sender, RoutedEventArgs e)
    {
        if (_isUpdatingMigrationMode)
        {
            return;
        }

        _isUpdatingMigrationMode = true;
        try
        {
            if (_vm == null) return;

            if (ModeSchemaAndData.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaAndData);
                Log("[OnMigrationModeChanged] Mode set to SchemaAndData");
            }
            else if (ModeSchemaOnly.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaOnly);
                Log("[OnMigrationModeChanged] Mode set to SchemaOnly");
            }
            else if (ModeDataOnly.IsChecked is true)
            {
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.DataOnly);
                Log("[OnMigrationModeChanged] Mode set to DataOnly");
            }
            else
            {
                // Fallback in case all radio buttons are unchecked: enforce a safe default
                SetMigrationMode(DatabaseMigrator.Core.Models.MigrationMode.SchemaAndData);
                if (ModeSchemaAndData.IsChecked is not true)
                {
                    ModeSchemaAndData.IsChecked = true;
                }
                Log("[OnMigrationModeChanged] No mode checked; defaulting to SchemaAndData");
            }
        }
        finally
        {
            _isUpdatingMigrationMode = false;
        }
    }

    private void OnConnectClicked(object? sender, RoutedEventArgs e)
    {
        // Below this point the connection fields the running migration reads for every table get overwritten.
        if (_vm == null || _vm.IsMigrating) return;
        
        try
        {
            // Read UI values
            int sourceType = SourceTypeCombo.SelectedIndex;
            int targetType = TargetTypeCombo.SelectedIndex;
            
            // Validate that the selected index corresponds to a valid DatabaseType
            var databaseTypeValues = Enum.GetValues(typeof(DatabaseType));
            int maxDatabaseType = databaseTypeValues.Length - 1;
            if (sourceType < 0 || sourceType > maxDatabaseType)
            {
                Log($"[MainWindow] Invalid source database type index: {sourceType}");
                ErrorTextBlock.Text = "Seleziona un tipo di database sorgente valido";
                return;
            }
            if (targetType < 0 || targetType > maxDatabaseType)
            {
                Log($"[MainWindow] Invalid target database type index: {targetType}");
                ErrorTextBlock.Text = "Seleziona un tipo di database destinazione valido";
                return;
            }
            
            Log($"[MainWindow] Source Type Index: {sourceType}");
            Log($"[MainWindow] Target Type Index: {targetType}");
            Log($"[MainWindow] Source Server: {SourceServerTextBox.Text}");
            Log($"[MainWindow] Source Port: {SourcePortTextBox.Text}");
            Log($"[MainWindow] Source Database: {SourceDatabaseTextBox.Text}");
            Log($"[MainWindow] Source Username: {SourceUsernameTextBox.Text}");
            
            // Mapping to enum: 0=SqlServer, 1=Oracle, 2=PostgreSQL
            ApplyToViewModel(_vm.SourceConnection!, ReadFields(source: true));
            ApplyToViewModel(_vm.TargetConnection!, ReadFields(source: false));

            Log($"[MainWindow] Executing ConnectDatabasesCommand...");
            _vm.ConnectDatabasesCommand.Execute(Unit.Default);
        }
        catch (Exception ex)
        {
            Log($"[MainWindow] Exception: {ex}");
            ErrorTextBlock.Text = $"Errore: {ex.Message}";
            StatusBarTextBlock.Text = "Errore durante la connessione";
        }
    }

    /// <summary>The connection a side's fields and boxes describe. Nothing is validated, connected or applied to the view model.</summary>
    private ConnectionInfo ReadFields(bool source)
    {
        var type = (DatabaseType)(source ? SourceTypeCombo : TargetTypeCombo).SelectedIndex;
        return source
            ? new ConnectionInfo
            {
                DatabaseType = type,
                Server = SourceServerTextBox.Text ?? "",
                Port = int.TryParse(SourcePortTextBox.Text, out int sp) ? sp : 1433,
                Database = SourceDatabaseTextBox.Text ?? "",
                Username = SourceUsernameTextBox.Text ?? "",
                Password = SourcePasswordTextBox.Text ?? "",
                TrustServerCertificate = SourceTrustServerCertificateCheckBox.IsChecked == true,
                RequireEncryption = SourceRequireEncryptionCheckBox.IsChecked == true
            }
            : new ConnectionInfo
            {
                DatabaseType = type,
                Server = TargetServerTextBox.Text ?? "",
                Port = int.TryParse(TargetPortTextBox.Text, out int tp) ? tp : 5432,
                Database = TargetDatabaseTextBox.Text ?? "",
                Username = TargetUsernameTextBox.Text ?? "",
                Password = TargetPasswordTextBox.Text ?? "",
                TrustServerCertificate = TargetTrustServerCertificateCheckBox.IsChecked == true,
                RequireEncryption = TargetRequireEncryptionCheckBox.IsChecked == true
            };
    }

    private static void ApplyToViewModel(ConnectionViewModel connection, ConnectionInfo info)
    {
        connection.SelectedDatabaseType = info.DatabaseType; // first: its setter resets the port to the type's default
        connection.Server = info.Server;
        connection.Port = info.Port;
        connection.Database = info.Database;
        connection.Username = info.Username;
        connection.Password = info.Password;
        connection.TrustServerCertificate = info.TrustServerCertificate;
        connection.RequireEncryption = info.RequireEncryption;
    }

    /// <summary>
    /// Saves what the fields and boxes show now, not what the last Connect left in the view model: a box ticked after it (a
    /// request for encryption) would otherwise be silently left out of the file. The live connections are not touched, so a
    /// save never makes unvalidated settings what Start Migration runs with. During a migration the connections in use are saved.
    /// </summary>
    private async Task<bool> SaveConfigurationToAsync(string path)
    {
        if (_vm == null) return false;
        if (_vm.IsMigrating)
            return await _vm.SaveConfigurationAsync(path);

        int maxType = Enum.GetValues(typeof(DatabaseType)).Length - 1;
        if (SourceTypeCombo.SelectedIndex < 0 || SourceTypeCombo.SelectedIndex > maxType ||
            TargetTypeCombo.SelectedIndex < 0 || TargetTypeCombo.SelectedIndex > maxType)
        {
            ErrorTextBlock.Text = "Seleziona un tipo di database valido";
            return false;
        }

        return await _vm.SaveConfigurationAsync(path, ReadFields(source: true), ReadFields(source: false));
    }

    private async void OnSaveConfigurationClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storageProvider = StorageProvider;
            if (storageProvider == null)
            {
                Log("[OnSaveConfigurationClicked] StorageProvider not available");
                return;
            }

            var configDir = MainWindowViewModel.GetConfigDirectory();
            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
                Log($"[OnSaveConfigurationClicked] Created configuration directory: {configDir}");
            }

            var startLocation = await storageProvider.TryGetFolderFromPathAsync(configDir);
            if (startLocation == null)
            {
                Log($"[OnSaveConfigurationClicked] Unable to resolve start location for path: {configDir}. Using default picker location.");
            }

            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Salva Configurazione",
                SuggestedFileName = $"config_{DateTime.Now:yyyyMMdd_HHmmss}.json",
                SuggestedStartLocation = startLocation,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("JSON Files") { Patterns = new[] { "*.json" } },
                    new FilePickerFileType("All Files") { Patterns = new[] { "*.*" } }
                }
            });

            if (file != null)
            {
                var result = file.Path.LocalPath;
                Log($"[OnSaveConfigurationClicked] Salvando in {result}");
                if (await SaveConfigurationToAsync(result))
                {
                    Log("[OnSaveConfigurationClicked] Configurazione salvata con successo");
                }
            }
        }
        catch (Exception ex)
        {
            Log($"[OnSaveConfigurationClicked] Errore: {ex.Message}");
            ErrorTextBlock.Text = $"Errore nel salvataggio: {ex.Message}";
        }
    }

    private async void OnLoadConfigurationClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storageProvider = StorageProvider;
            if (storageProvider == null)
            {
                Log("[OnLoadConfigurationClicked] StorageProvider not available");
                return;
            }

            var configDir = MainWindowViewModel.GetConfigDirectory();
            var startLocation = await storageProvider.TryGetFolderFromPathAsync(configDir);

            var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Carica Configurazione",
                SuggestedStartLocation = startLocation,
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("JSON Files") { Patterns = new[] { "*.json" } },
                    new FilePickerFileType("All Files") { Patterns = new[] { "*.*" } }
                }
            });

            if (files != null && files.Count > 0)
            {
                var filePath = files[0].Path.LocalPath;
                Log($"[OnLoadConfigurationClicked] Caricando da {filePath}");
                if (await _vm!.LoadConfigurationAsync(filePath))
                {
                    Log("[OnLoadConfigurationClicked] Configurazione caricata con successo");
                    ShowConnectionsInFields();
                    StatusBarTextBlock.Text = "Configurazione caricata";
                }
            }
        }
        catch (Exception ex)
        {
            Log($"[OnLoadConfigurationClicked] Errore: {ex.Message}");
            ErrorTextBlock.Text = $"Errore nel caricamento: {ex.Message}";
        }
    }

    /// <summary>Puts the view model's connections into the fields of the Connections tab, boxes included.</summary>
    private void ShowConnectionsInFields()
    {
        // A box left behind would be read back by the next Connect: "off" over a loaded "encryption required" opens a plaintext
        // connection. The view model's own properties are read, not its ConnectionInfo (null while a server or database is blank).
        if (_vm?.SourceConnection is { } source)
        {
            SourceTypeCombo.SelectedIndex = (int)source.SelectedDatabaseType;
            SourceServerTextBox.Text = source.Server;
            SourcePortTextBox.Text = source.Port.ToString();
            SourceDatabaseTextBox.Text = source.Database;
            SourceUsernameTextBox.Text = source.Username;
            SourcePasswordTextBox.Text = source.Password;
            SourceTrustServerCertificateCheckBox.IsChecked = source.TrustServerCertificate;
            SourceRequireEncryptionCheckBox.IsChecked = source.RequireEncryption;
        }

        if (_vm?.TargetConnection is { } target)
        {
            TargetTypeCombo.SelectedIndex = (int)target.SelectedDatabaseType;
            TargetServerTextBox.Text = target.Server;
            TargetPortTextBox.Text = target.Port.ToString();
            TargetDatabaseTextBox.Text = target.Database;
            TargetUsernameTextBox.Text = target.Username;
            TargetPasswordTextBox.Text = target.Password;
            TargetTrustServerCertificateCheckBox.IsChecked = target.TrustServerCertificate;
            TargetRequireEncryptionCheckBox.IsChecked = target.RequireEncryption;
        }
    }

    // ── Tab "Genera Script" ──────────────────────────────────────────────

    private async void OnScriptLoadObjectsClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || !_vm.IsConnected) return;
        try
        {
            await _vm.ScriptGeneration.LoadObjectsAsync();
        }
        catch (Exception ex)
        {
            Log($"[OnScriptLoadObjectsClicked] Errore: {ex.Message}");
        }
    }

    private async void OnScriptGenerateClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm == null || !_vm.IsConnected) return;
        try
        {
            var storageProvider = StorageProvider;
            if (storageProvider == null)
            {
                Log("[OnScriptGenerateClicked] StorageProvider non disponibile");
                return;
            }

            string dbName = _vm.SourceConnection?.ConnectionInfo?.Database ?? "database";
            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Genera Script su File",
                SuggestedFileName = $"script_{dbName}_{DateTime.Now:yyyyMMdd_HHmmss}.sql",
                DefaultExtension = "sql",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Script SQL") { Patterns = new[] { "*.sql" } },
                    new FilePickerFileType("Tutti i file") { Patterns = new[] { "*.*" } }
                }
            });

            if (file == null) return;
            string path = file.Path.LocalPath;
            Log($"[OnScriptGenerateClicked] Generazione script in {path}");
            await _vm.ScriptGeneration.GenerateScriptAsync(path);
        }
        catch (Exception ex)
        {
            Log($"[OnScriptGenerateClicked] Errore: {ex.Message}");
        }
    }

    private void OnScriptDialectChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;
        _vm.ScriptGeneration.SelectedDialect = ComboIndexToDialect(ScriptDialectCombo.SelectedIndex);
    }

    private void OnScriptTypeFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;
        DatabaseObjectType? filter = ScriptTypeFilterCombo.SelectedIndex switch
        {
            1 => DatabaseObjectType.Table,
            2 => DatabaseObjectType.View,
            3 => DatabaseObjectType.StoredProcedure,
            4 => DatabaseObjectType.Function,
            5 => DatabaseObjectType.Trigger,
            6 => DatabaseObjectType.Sequence,
            7 => DatabaseObjectType.Index,
            _ => null
        };
        _vm.ScriptGeneration.SetTypeFilter(filter);
    }

    private static int DialectToComboIndex(DatabaseType type) => type switch
    {
        DatabaseType.SqlServer => 0,
        DatabaseType.PostgreSQL => 1,
        DatabaseType.Oracle => 2,
        _ => 0
    };

    private static DatabaseType ComboIndexToDialect(int index) => index switch
    {
        1 => DatabaseType.PostgreSQL,
        2 => DatabaseType.Oracle,
        _ => DatabaseType.SqlServer
    };

    private async void ShowAbout()
    {
        try
        {
            await new AboutWindow().ShowDialog(this);
        }
        catch (Exception ex)
        {
            Log($"[ShowAbout] {ex.Message}");
        }
    }
}
