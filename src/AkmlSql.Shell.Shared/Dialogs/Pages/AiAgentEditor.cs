#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AkmlSql.Core.Config;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Shell.Shared.Ai;
using AkmlSql.Shell.Shared.Ipc;
using AkmlSql.Shell.Shared.Ui.Theme;
using Serilog;

namespace AkmlSql.Shell.Shared.Dialogs.Pages
{
    /// <summary>
    /// 2026-11 master–detail redesign (SSMS layout B): the form for ONE agent, hosted by
    /// <see cref="AiAgentEditorDialog"/> when the user clicks Add… or Edit… on the AI assistance
    /// page. It edits a <see cref="Draft"/> — a copy of the working-copy agent — so Cancel is
    /// free; the page copies the draft back on OK and the Options window's OK saves it.
    ///
    /// <para>Kept from the always-open editor it replaces: provider-switch model autofill,
    /// name rules V1–V3 on focus loss, the masked key with Show, the key help, the decrypt-failure
    /// notice and guard (PR #251 review finding 2), health reset on a connection edit (R10,
    /// T086), the two local test refusals (T087) and the test flow (FR-054, T084/T085).</para>
    ///
    /// <para>The key box starts empty; left empty it keeps the stored key, unless the provider
    /// changed — a key belongs to its provider (and a custom endpoint's key to its server), so
    /// switching drops it.</para>
    ///
    /// <para>2026-12 (owner request): Add… starts from a template (<see cref="AiProviderTemplates"/>:
    /// Groq, OpenRouter, DeepSeek… as the Custom provider on their OpenAI-compatible base URL), and
    /// Show on an empty key box puts the stored key in it. A revealed key left as it is keeps the
    /// stored value exactly (no re-wrap); a provider or server change takes it out of the box.</para>
    ///
    /// <para>UI test 2026-12-29: values that came from a template or a provider's defaults follow the
    /// Provider box, and so does the saved agent's own address (SS-3). A typed key follows neither a
    /// template nor the Provider box to another service: it leaves the box and is back when its service
    /// is (SS-2). What the user typed by hand stays, and so does the key while the Endpoint box is being
    /// typed in. A refusal and a test outcome leave with the service they name, and a test's answer that
    /// comes after an edit is neither shown nor recorded.</para>
    /// </summary>
    internal sealed class AiAgentEditor
    {
        /// <summary>The template list's first entry: nothing picked.</summary>
        internal const string NoTemplate = "(Choose a template)";

        private readonly PageTheme _theme;
        private readonly IReadOnlyList<AiAgent> _siblings;
        private readonly string _originalProvider;
        private readonly string _originalEndpoint;
        private readonly string _originalModel;
        private readonly string _storedKey;
        private readonly bool _storedKeyUnreadable;
        private readonly Func<int> _timeoutSeconds;
        private readonly SolidColorBrush _successBrush;
        private readonly SolidColorBrush _failureBrush;
        private readonly Brush _idleBrush;
        private bool _suppressEdits;
        private bool _suppressKeySync;

        /// <summary>The name a template (or Add…) suggested; a template renames only a name still equal to it.</summary>
        private string? _autoName;

        /// <summary><see cref="_autoName"/> is a service's name, so it changes with the service.</summary>
        private bool _namedAfterService;

        /// <summary>A template or the Provider box is filling the other boxes: their changes are not the user's.</summary>
        private bool _movingService;

        /// <summary>The service the key in the box was typed for; null while there is no typed key or no service yet.</summary>
        private (string Provider, string Endpoint)? _typedKeyFor;

        /// <summary>The service whose typed key was taken out of the box, for the hint.</summary>
        private string? _removedKeyOf;

        /// <summary>The typed keys taken out of the box, one per service, until the form is back at theirs. Never saved.</summary>
        private readonly List<(string Provider, string Endpoint, string Key)> _setAsideKeys = new List<(string, string, string)>();

        /// <summary>The service the refusal and the test outcome speak of.</summary>
        private (string Provider, string Endpoint) _messagesFor;

        /// <summary>Counts the connection edits, so that a test's answer is matched with the values it was asked for.</summary>
        private int _edits;
        private bool _testing;

        /// <summary>The stored key Show put in the box, while it is there.</summary>
        private string? _revealedKey;

        private readonly ComboBox _template;
        private readonly TextBlock _templateHint;
        private readonly TextBlock _keyHelpText;

        // Field names match the old page editor's, so the reflection-based tests read the same.
        private readonly TextBox _name;
        private readonly TextBlock _nameError;
        private readonly CheckBox _agentEnabled;
        private readonly ComboBox _provider;
        private readonly TextBox _model;
        private readonly TextBox _apiKey;
        private readonly PasswordBox _keyMask;
        private readonly Button _showKey;
        private readonly Button _keyHelpLink;
        private readonly Border _keyHelp;
        private readonly Border _keyNotice;
        private readonly TextBlock _keyHint;
        private readonly FrameworkElement _keyRow;
        private readonly TextBlock _localKeyNote;
        private readonly TextBox _endpoint;
        private readonly TextBlock _endpointHint;
        private readonly Button _testButton;
        private readonly TextBlock _testResult;
        private readonly TextBlock _error;

        /// <summary>The agent being edited — a copy; the page copies it back on OK.</summary>
        internal AiAgent Draft { get; }

        /// <summary>True for Add… (a fresh agent), false for Edit….</summary>
        internal bool IsNew { get; }

        /// <summary>The form, for the dialog to host.</summary>
        internal StackPanel Root { get; }

        internal PageTheme Theme => _theme;

        internal string Title => IsNew
            ? "Add AI agent"
            : "Edit AI agent: " + ((Draft.Name ?? string.Empty).Trim().Length > 0 ? Draft.Name.Trim() : "(unnamed)");

        // Test seams (the shell test assembly compiles these sources in).
        internal ComboBox TemplateCombo => _template;
        internal TextBlock TemplateHint => _templateHint;
        internal TextBlock KeyHelpText => _keyHelpText;
        internal TextBox NameBox => _name;
        internal CheckBox EnabledToggle => _agentEnabled;
        internal ComboBox ProviderCombo => _provider;
        internal TextBox ModelBox => _model;
        internal TextBox KeyBox => _apiKey;
        internal PasswordBox KeyMask => _keyMask;
        internal Button ShowKeyButton => _showKey;
        internal Button KeyHelpLink => _keyHelpLink;
        internal Border KeyHelp => _keyHelp;
        internal Border KeyNotice => _keyNotice;
        internal TextBlock KeyHint => _keyHint;
        internal FrameworkElement KeyRow => _keyRow;
        internal TextBox EndpointBox => _endpoint;
        internal Button TestButton => _testButton;
        internal TextBlock TestResult => _testResult;
        internal TextBlock NameError => _nameError;
        internal TextBlock ErrorLine => _error;

        /// <summary>Opens a key page; a test replaces it so that no browser starts.</summary>
        internal Action<Uri> OpenLink { get; set; } = OpenInBrowser;

        /// <param name="theme">The Options window's page theme.</param>
        /// <param name="draft">A copy of the agent to edit (or a fresh agent for Add…).</param>
        /// <param name="siblings">Every OTHER agent in the working copy — the name rules compare against them.</param>
        /// <param name="isNew">Add… rather than Edit….</param>
        /// <param name="timeoutSeconds">The Options window's current timeout, the test's wait budget.</param>
        internal AiAgentEditor(PageTheme theme, AiAgent draft, IReadOnlyList<AiAgent> siblings, bool isNew,
            Func<int>? timeoutSeconds = null)
        {
            _theme = theme;
            Draft = draft;
            _siblings = siblings;
            IsNew = isNew;
            _timeoutSeconds = timeoutSeconds ?? (() => draft.Timeout);
            _originalProvider = AiProviderIds.Normalize(draft.Provider);
            _originalEndpoint = draft.Endpoint ?? string.Empty;
            _originalModel = draft.Model ?? string.Empty;
            _storedKey = draft.ApiKey ?? string.Empty;
            _storedKeyUnreadable = draft.KeyDecryptFailed;
            _autoName = isNew ? draft.Name : null;
            var dark = ReferenceEquals(theme, PageTheme.Dark);
            _successBrush = AiAgentListView.BadgeBrushFor(AgentHealthStatus.Ready, dark);
            _failureBrush = AiAgentListView.BadgeBrushFor(AgentHealthStatus.Failed, dark);

            var rows = new RowFactory(theme);
            Root = new StackPanel { Margin = new Thickness(0) };

            // 2026-12: Add… starts from a template — one pick fills the provider, model, endpoint and
            // name; every box stays editable. Edit… keeps the agent's own values and hides the list.
            var templateNames = new string[AiProviderTemplates.All.Count + 1];
            templateNames[0] = NoTemplate;
            for (var i = 0; i < AiProviderTemplates.All.Count; i++) templateNames[i + 1] = AiProviderTemplates.All[i].Name;
            var templateRow = new StackPanel();
            (_, _template) = rows.AddDropdown(templateRow, "Start from a template", templateNames, string.Empty, width: 300);
            _template.ToolTip = "Fill in the provider, model and endpoint of a well-known AI service — Groq, OpenRouter, DeepSeek, Mistral and more";
            AutomationProperties.SetName(_template, "Template");
            _templateHint = rows.MakeDescription(TemplateIdleHint);
            _templateHint.Margin = new Thickness(0, -8, 0, 12);
            templateRow.Children.Add(_templateHint);
            templateRow.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
            Root.Children.Add(templateRow);

            // Name ─ Enabled on one row.
            var nameRow = new Grid();
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nameColumn = new StackPanel();
            (_, _name) = rows.AddTextInput(nameColumn, "Name", string.Empty, stretch: true);
            _name.ToolTip = "A friendly name for this agent — shown in the chat picker and feature assignments";
            AutomationProperties.SetName(_name, "Agent name");
            nameRow.Children.Add(nameColumn);
            _agentEnabled = new CheckBox
            {
                Content = "Enabled",
                Foreground = theme.FgPrimary,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12, 0, 0, 18),
                ToolTip = "Turn this agent on or off — a turned-off agent is hidden from the chat picker and skipped by feature assignments and the fallback order",
            };
            AutomationProperties.SetName(_agentEnabled, "Agent enabled");
            Grid.SetColumn(_agentEnabled, 1);
            nameRow.Children.Add(_agentEnabled);
            Root.Children.Add(nameRow);

            _nameError = new TextBlock
            {
                FontSize = 11,
                Margin = new Thickness(0, -6, 0, 10),
                TextWrapping = TextWrapping.Wrap,
                Foreground = _failureBrush,
                Visibility = Visibility.Collapsed,
            };
            Root.Children.Add(_nameError);

            // Provider ─ Model on one row.
            var providerNames = new string[AiAssistancePage.Providers.Length];
            for (var i = 0; i < providerNames.Length; i++) providerNames[i] = AiAssistancePage.Providers[i].Display;
            var pairRow = new Grid();
            pairRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pairRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var providerColumn = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            (_, _provider) = rows.AddDropdown(providerColumn, "Provider", providerNames, string.Empty, width: 180);
            _provider.ToolTip = "The AI provider this agent sends requests to";
            AutomationProperties.SetName(_provider, "Provider");
            var modelColumn = new StackPanel();
            (_, _model) = rows.AddTextInput(modelColumn, "Model", "e.g. claude-sonnet-4-6, gpt-4o, gemini-flash-latest, llama3.1:8b", stretch: true);
            AutomationProperties.SetName(_model, "Model");
            Grid.SetColumn(modelColumn, 1);
            pairRow.Children.Add(providerColumn);
            pairRow.Children.Add(modelColumn);
            Root.Children.Add(pairRow);

            // API key: a masked face over the TextBox every flow reads, Show/Hide, the help link.
            var keyRow = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var keyHeader = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
            _keyHelpLink = MakeLinkButton(theme, "Where do I get a key?");
            DockPanel.SetDock(_keyHelpLink, Dock.Right);
            keyHeader.Children.Add(_keyHelpLink);
            var keyLabel = rows.MakeFieldLabel("API key");
            keyLabel.Margin = new Thickness(0);
            keyLabel.VerticalAlignment = VerticalAlignment.Center;
            keyHeader.Children.Add(keyLabel);
            keyRow.Children.Add(keyHeader);

            var keyLine = new Grid();
            keyLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _apiKey = new TextBox
            {
                Background = theme.Input,
                Foreground = theme.FgPrimary,
                BorderBrush = theme.ComboBorder,
                BorderThickness = new Thickness(1),
                CaretBrush = theme.Caret,
                FontSize = 13,
                Height = 28,
                Padding = new Thickness(6, 4, 6, 4),
                Visibility = Visibility.Collapsed,
                Tag = "password",
                ToolTip = "The API key for the selected provider",
            };
            _keyMask = new PasswordBox
            {
                Background = theme.Input,
                Foreground = theme.FgPrimary,
                BorderBrush = theme.ComboBorder,
                BorderThickness = new Thickness(1),
                CaretBrush = theme.Caret,
                FontSize = 13,
                Height = 28,
                Padding = new Thickness(6, 4, 6, 4),
                ToolTip = "The API key for the selected provider",
            };
            AutomationProperties.SetName(_apiKey, "API key");
            AutomationProperties.SetName(_keyMask, "API key");
            keyLine.Children.Add(_keyMask);
            keyLine.Children.Add(_apiKey);
            _showKey = AiAgentListView.MakeButton("Show", "Show the API key", theme);
            _showKey.Margin = new Thickness(8, 0, 0, 0);
            _showKey.MinWidth = 60;
            Grid.SetColumn(_showKey, 1);
            keyLine.Children.Add(_showKey);
            keyRow.Children.Add(keyLine);

            _keyHint = rows.MakeDescription(string.Empty);
            _keyHint.Margin = new Thickness(0, 4, 0, 0);
            keyRow.Children.Add(_keyHint);
            Root.Children.Add(keyRow);
            _keyRow = keyRow;

            // A local provider needs no key: the row gives way to one line saying so.
            _localKeyNote = rows.MakeDescription(string.Empty);
            _localKeyNote.Margin = new Thickness(0, 0, 0, 12);
            _localKeyNote.Visibility = Visibility.Collapsed;
            Root.Children.Add(_localKeyNote);

            _keyNotice = new Border
            {
                BorderBrush = theme.FgAccent,
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, -4, 0, 12),
                Background = theme.Panel,
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "The stored API key could not be decrypted on this machine (it may come " +
                           "from a roamed profile or a restored backup). The stored value is kept " +
                           "until you type a new key.",
                    Foreground = theme.FgSecondary,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            Root.Children.Add(_keyNotice);

            // The help names the selected service's key page first (a link), then the general list.
            _keyHelpText = new TextBlock
            {
                Foreground = theme.FgSecondary,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
            };
            _keyHelp = new Border
            {
                BorderBrush = theme.FgAccent,
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, -4, 0, 12),
                Background = theme.Panel,
                Visibility = Visibility.Collapsed,
                Child = _keyHelpText,
            };
            Root.Children.Add(_keyHelp);

            var endpointRow = new StackPanel();
            (_, _endpoint) = rows.AddTextInput(endpointRow, "Endpoint URL", string.Empty, stretch: true);
            AutomationProperties.SetName(_endpoint, "Endpoint URL");
            _endpointHint = rows.MakeDescription(string.Empty);
            _endpointHint.Margin = new Thickness(0, -8, 0, 12);
            endpointRow.Children.Add(_endpointHint);
            Root.Children.Add(endpointRow);

            // Test connection, under the fields it tests; the outcome on the same line.
            _testButton = new Button
            {
                Content = "Test connection",
                MinWidth = 130,
                Height = 28,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ThemedButton.ApplySecondary(_testButton, theme);
            AutomationProperties.SetName(_testButton, "Test AI provider connection");
            _testResult = new TextBlock
            {
                Text = TestIdleText,
                Foreground = theme.FgSecondary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            _idleBrush = _testResult.Foreground;
            var testGrid = new Grid();
            testGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            testGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            testGrid.Children.Add(_testButton);
            Grid.SetColumn(_testResult, 1);
            testGrid.Children.Add(_testResult);
            Root.Children.Add(new Border
            {
                BorderBrush = theme.Border,
                BorderThickness = new Thickness(1),
                Background = theme.Main,
                Margin = new Thickness(0, 2, 0, 10),
                Child = new Border
                {
                    BorderBrush = theme.FgAccent,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 8, 12, 8),
                    Child = testGrid,
                },
            });

            // The OK refusal, in the form rather than a modal over a modal.
            _error = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = _failureBrush,
                Visibility = Visibility.Collapsed,
            };
            AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
            Root.Children.Add(_error);

            WireEvents();
            Bind();
        }

        // ── Binding and committing ───────────────────────────────────────────────

        private void WireEvents()
        {
            _provider.SelectionChanged += (_, _) =>
            {
                if (!_suppressEdits && !_movingService) FollowProvider();
                UpdateProviderRows();
                ResetHealthOnEdit();
            };
            _template.SelectionChanged += (_, _) =>
            {
                if (_suppressEdits) return;
                var template = SelectedTemplate;
                if (template != null) ApplyTemplate(template);
                UpdateTemplateHint();
            };
            _model.TextChanged += (_, _) => ResetHealthOnEdit();
            _endpoint.TextChanged += (_, _) =>
            {
                ResetHealthOnEdit();
                if (!_suppressEdits && !_movingService) NoteTypedKeyOwner();
                // A custom endpoint's key belongs to its server: the hint and a revealed key follow the host.
                if (!_suppressEdits) UpdateProviderRows();
            };
            _apiKey.TextChanged += (_, _) =>
            {
                ResetHealthOnEdit();
                if (_suppressEdits) return;
                NoteTypedKeyOwner();
                _removedKeyOf = null;
                UpdateProviderRows();   // the hint and the notice about an unreadable key follow what is in the box
            };

            // The masked face mirrors the TextBox both ways; every flow reads _apiKey.Text.
            _keyMask.PasswordChanged += (_, _) =>
            {
                if (_suppressKeySync) return;
                _suppressKeySync = true;
                try
                {
                    if (!string.Equals(_apiKey.Text ?? string.Empty, _keyMask.Password, StringComparison.Ordinal))
                        _apiKey.Text = _keyMask.Password;
                }
                finally { _suppressKeySync = false; }
            };
            _apiKey.TextChanged += (_, _) =>
            {
                if (_suppressKeySync) return;
                _suppressKeySync = true;
                try
                {
                    var text = _apiKey.Text ?? string.Empty;
                    if (!string.Equals(_keyMask.Password, text, StringComparison.Ordinal))
                        _keyMask.Password = text;
                }
                finally { _suppressKeySync = false; }
            };
            _showKey.Click += (_, _) => ToggleKeyShown();
            _keyHelpLink.Click += (_, _) => SetKeyHelpOpen(_keyHelp.Visibility != Visibility.Visible);
            _name.LostFocus += (_, _) => ValidateNameOnFocusLoss();
            _testButton.Click += async (_, _) => await RunProviderTestAsync();
        }

        /// <summary>Replays the draft into the boxes. A bind is not an edit: no health reset, no autofill.</summary>
        private void Bind()
        {
            _suppressEdits = true;
            try
            {
                _name.Text = Draft.Name ?? string.Empty;
                _agentEnabled.IsChecked = Draft.Enabled;
                var index = Array.FindIndex(AiAssistancePage.Providers, p => p.Id == _originalProvider);
                _provider.SelectedIndex = index >= 0 ? index : 0;
                _model.Text = Draft.Model ?? string.Empty;
                _apiKey.Text = string.Empty;   // the stored key is shown only on Show
                _endpoint.Text = Draft.Endpoint ?? string.Empty;
            }
            finally { _suppressEdits = false; }
            _messagesFor = CurrentService;
            UpdateProviderRows();
        }

        /// <summary>The canonical id of the provider in the box ("" for "(None)").</summary>
        internal string SelectedProviderId
        {
            get
            {
                var index = _provider.SelectedIndex;
                return index > 0 && index < AiAssistancePage.Providers.Length ? AiAssistancePage.Providers[index].Id : string.Empty;
            }
        }

        private string SelectedProviderDisplay
        {
            get
            {
                var index = _provider.SelectedIndex;
                return index > 0 && index < AiAssistancePage.Providers.Length ? AiAssistancePage.Providers[index].Display : string.Empty;
            }
        }

        /// <summary>
        /// A stored key exists and still belongs to the provider in the box — and, for a custom
        /// endpoint, to the server in the Endpoint box (a Groq key is not kept for OpenRouter).
        /// </summary>
        private bool StoredKeyApplies =>
            _storedKey.Length > 0
            && string.Equals(SelectedProviderId, _originalProvider, StringComparison.Ordinal)
            && (SelectedProviderId != AiProviderIds.Custom || AiProviderTemplates.SameServer(_originalEndpoint, _endpoint.Text));

        private static bool IsLocal(string providerId) => providerId == AiProviderIds.Ollama || providerId == AiProviderIds.LmStudio;

        /// <summary>The key in the box; none for a local provider, whose key box is hidden.</summary>
        private string KeyToUse => IsLocal(SelectedProviderId) ? string.Empty : _apiKey.Text ?? string.Empty;

        /// <summary>The provider and the address in the boxes.</summary>
        private (string Provider, string Endpoint) CurrentService => (SelectedProviderId, (_endpoint.Text ?? string.Empty).Trim());

        /// <summary>The template the values in the boxes look like (by endpoint host, else provider), or null.</summary>
        private AiProviderTemplate? CurrentTemplate => AiProviderTemplates.Match(SelectedProviderId, _endpoint.Text);

        /// <summary>The template picked in the list, or null for "(Choose a template)".</summary>
        private AiProviderTemplate? SelectedTemplate
        {
            get
            {
                var index = _template.SelectedIndex;
                return index > 0 && index <= AiProviderTemplates.All.Count ? AiProviderTemplates.All[index - 1] : null;
            }
        }

        /// <summary>Writes the boxes into <see cref="Draft"/>.</summary>
        internal void Commit()
        {
            Draft.Name = (_name.Text ?? string.Empty).Trim();
            Draft.Enabled = _agentEnabled.IsChecked == true;
            Draft.Provider = SelectedProviderId;
            Draft.Model = (_model.Text ?? string.Empty).Trim();
            var keyText = KeyToUse;
            if (keyText.Length > 0 && _revealedKey != null && keyText == _revealedKey && StoredKeyApplies)
            {
                // The stored key Show put in the box, unchanged: keep the stored value as it was
                // (a fresh DPAPI wrap would differ byte for byte and mark the agent changed).
                Draft.ApiKey = _storedKey;
            }
            else if (keyText.Length > 0)
            {
                // FR-008: keys are DPAPI-wrapped at rest; an already-wrapped value is never re-wrapped.
                Draft.ApiKey = ApiKeyProtector.IsProtected(keyText) ? keyText : ApiKeyProtector.Protect(keyText);
                Draft.KeyDecryptFailed = false;
            }
            else if (StoredKeyApplies)
            {
                // Left empty: keep the stored key — even one this machine cannot decrypt
                // (review finding 2: a save must never blank a key the user did not touch).
                Draft.ApiKey = _storedKey;
            }
            else
            {
                Draft.ApiKey = string.Empty;
                Draft.KeyDecryptFailed = false;
            }
            Draft.Endpoint = (_endpoint.Text ?? string.Empty).Trim();
        }

        /// <summary>
        /// The dialog's OK: commit, then validate the draft against every other agent (V1–V11).
        /// Returns the message shown in the form, or null when the draft may be accepted.
        /// </summary>
        internal string? TryAccept()
        {
            Commit();
            string? error;
            AiProviderTemplate? keyPageOf = null;
            if (SelectedProviderId.Length == 0)
            {
                error = "Choose a provider.";
            }
            else
            {
                var all = new List<AiAgent>(_siblings) { Draft };
                error = AiAgentResolver.Validate(Draft, all, Draft.KeyDecryptFailed);
                // A custom endpoint's key is optional in general, but a known service refuses every request without one.
                if (error == null && SelectedProviderId == AiProviderIds.Custom && string.IsNullOrEmpty(Draft.ApiKey)
                    && CurrentTemplate is { NeedsKey: true } service)
                {
                    error = service.Name + " needs an API key. Create one at " + service.KeyUrl + ".";
                    keyPageOf = service;
                }
            }
            ShowText(_error, error ?? string.Empty, keyPageOf);
            _error.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
            return error;
        }

        private void UpdateProviderRows()
        {
            var providerId = SelectedProviderId;
            var display = SelectedProviderDisplay;
            var local = IsLocal(providerId);
            _keyRow.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
            _localKeyNote.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
            _localKeyNote.Text = local ? display + " runs locally and needs no API key." : string.Empty;
            if (local) _keyHelp.Visibility = Visibility.Collapsed;

            ClearMessagesIfMoved();
            DropRevealedKeyIfMoved();
            var service = CurrentTemplate;
            var keyText = _apiKey.Text ?? string.Empty;
            if (_storedKeyUnreadable)
            {
                // The unreadable key is the agent's only while its service is in the form and no other key is.
                Draft.KeyDecryptFailed = StoredKeyApplies && keyText.Length == 0;
                _keyNotice.Visibility = Draft.KeyDecryptFailed ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_storedKey.Length > 0 && !StoredKeyApplies && providerId.Length > 0)
                _keyHint.Text = providerId == AiProviderIds.Custom && _originalProvider == AiProviderIds.Custom
                    ? "The stored key belongs to the previous endpoint's server and is removed. Paste a key for this one."
                    : "The stored key belongs to the previous provider and is removed. Paste a key for " + display + ".";
            else if (StoredKeyApplies && Draft.KeyDecryptFailed)
                _keyHint.Text = "Type the key again to replace the one this machine cannot read.";
            else if (StoredKeyApplies && _revealedKey != null && keyText == _revealedKey)
                _keyHint.Text = "This is the stored key. Leave it as it is to keep it.";
            else if (StoredKeyApplies && keyText.Length > 0)
                _keyHint.Text = "This key replaces the stored one. It is stored encrypted.";
            else if (StoredKeyApplies)
                _keyHint.Text = "A key is stored. Leave this empty to keep it, or click Show to see it.";
            else if (providerId == AiProviderIds.Custom && service is { NeedsKey: true })
                _keyHint.Text = "Paste the key from " + service.Name + "'s console. It is stored encrypted.";
            else if (providerId == AiProviderIds.Custom)
                _keyHint.Text = "Optional for a custom endpoint.";
            else
                _keyHint.Text = "Paste the key from your provider's console. It is stored encrypted.";
            if (_removedKeyOf != null && providerId.Length > 0)
                _keyHint.Text = "The key you typed was for " + _removedKeyOf + " and is removed. " + _keyHint.Text;

            _endpointHint.Text = providerId == AiProviderIds.Custom
                ? "Required: the service's OpenAI-compatible base URL, such as https://api.groq.com/openai/v1."
                : AiAgentResolver.RequiresEndpoint(providerId)
                    ? "Required for " + display + "."
                    : providerId.Length == 0
                        ? "Leave empty to use the provider's standard endpoint."
                        : "Leave empty to use " + display + "'s standard endpoint.";
            UpdateKeyHelp(service);
        }

        // ── Provider changed by hand ─────────────────────────────────────────────

        /// <summary>
        /// The Provider box was changed: what belongs to another provider leaves the form. An obviously
        /// foreign model gets the new provider's default ("claude-sonnet-5" left behind on an Anthropic →
        /// Gemini switch reached Google verbatim), and so do a template's model and address and the saved
        /// agent's address (UI test 2026-12-29, SS-3: a Kimi key went to Groq). Going back to the saved
        /// agent's provider brings its own values back; the arrow keys pass every provider on the way.
        /// </summary>
        private void FollowProvider()
        {
            _template.SelectedIndex = 0;   // the form no longer shows the template; it can be picked again
            var providerId = SelectedProviderId;
            if (providerId.Length == 0) return;
            var defaults = AiProviderTemplates.Match(providerId, null);
            var back = providerId == _originalProvider;

            _movingService = true;
            try
            {
                var endpoint = (_endpoint.Text ?? string.Empty).Trim();
                var savedForAnother = !back && _originalEndpoint.Length > 0 && AiProviderTemplates.SameServer(_originalEndpoint, endpoint);
                if (savedForAnother || IsEndpointOfAnotherProvider(endpoint, providerId) || (back && endpoint.Length == 0))
                    _endpoint.Text = back ? _originalEndpoint : defaults?.Resolve(_ => true).Endpoint ?? string.Empty;

                var model = (_model.Text ?? string.Empty).Trim();
                if (model.Length == 0 || IsModelOfAnotherProvider(model, providerId))
                    _model.Text = back && _originalModel.Length > 0 ? _originalModel : defaults?.Model ?? string.Empty;
            }
            finally { _movingService = false; }

            if (_namedAfterService && CurrentTemplate is { } service) SuggestName(service.Name);
            MoveTypedKey();
        }

        private static bool IsEndpointOfAnotherProvider(string endpoint, string providerId)
        {
            foreach (var t in AiProviderTemplates.All)
            {
                if (t.Endpoint.Length > 0 && t.ProviderId != providerId && AiProviderTemplates.SameServer(t.Endpoint, endpoint)) return true;
            }
            return false;
        }

        private static bool IsModelOfAnotherProvider(string model, string providerId)
        {
            var own = AiModelFamily.Detect(AiModelFamily.DefaultModelFor(providerId));
            if (own != null && AiModelFamily.Detect(model) is { } family && family != own) return true;
            foreach (var t in AiProviderTemplates.All)
            {
                if (t.ProviderId != providerId && string.Equals(t.Model, model, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Remembers which service the typed key is for. While the boxes name none — "(None)", or a custom
        /// provider without an address — the key keeps the service it had.
        /// </summary>
        private void NoteTypedKeyOwner()
        {
            var text = _apiKey.Text ?? string.Empty;
            var (provider, endpoint) = CurrentService;
            if (text.Length == 0 || string.Equals(text, _revealedKey, StringComparison.Ordinal))
                _typedKeyFor = null;
            else if (provider == AiProviderIds.Custom ? AiProviderTemplates.HostOf(endpoint) != null : provider.Length > 0 && !IsLocal(provider))
                _typedKeyFor = (provider, endpoint);
        }

        private static bool IsSameService((string Provider, string Endpoint) a, (string Provider, string Endpoint) b) =>
            a.Provider == b.Provider && (a.Provider != AiProviderIds.Custom || AiProviderTemplates.SameServer(a.Endpoint, b.Endpoint));

        /// <summary>
        /// UI test 2026-12-29, SS-2: a typed key is not kept for another service — the rule a stored key
        /// has. It is set aside and is back in the box when its service is back in the form. A key typed
        /// before any service was chosen stays and belongs to the first one.
        /// </summary>
        private void MoveTypedKey()
        {
            var service = CurrentService;
            if (service.Provider.Length == 0) return;
            DropRevealedKeyIfMoved();
            if (_typedKeyFor is { } owner && !IsSameService(owner, service))
            {
                _setAsideKeys.RemoveAll(k => IsSameService((k.Provider, k.Endpoint), owner));
                _setAsideKeys.Add((owner.Provider, owner.Endpoint, _apiKey.Text));
                _typedKeyFor = null;
                _removedKeyOf = AiProviderTemplates.ServiceName(owner.Provider, owner.Endpoint);
                _suppressEdits = true;
                try { _apiKey.Text = string.Empty; }
                finally { _suppressEdits = false; }
            }

            var at = _setAsideKeys.FindIndex(k => IsSameService((k.Provider, k.Endpoint), service));
            if (at >= 0 && (_apiKey.Text ?? string.Empty).Length == 0)
            {
                var key = _setAsideKeys[at].Key;
                _setAsideKeys.RemoveAt(at);
                _apiKey.Text = key;   // as if typed again: the owner and the hint follow
            }
            else
            {
                NoteTypedKeyOwner();
            }
        }

        // ── Templates (2026-12) ──────────────────────────────────────────────────

        private const string TemplateIdleHint =
            "Fills in the provider, model and endpoint of a well-known service. You can change them afterwards.";

        /// <summary>
        /// Puts <paramref name="template"/>'s provider, model and endpoint in the boxes, and its name
        /// when the name is still the one suggested. The user pastes the key; one typed for another
        /// service leaves the box.
        /// </summary>
        internal void ApplyTemplate(AiProviderTemplate template)
        {
            var (providerId, endpoint) = template.Resolve(_ => true);   // SSMS has every canonical provider
            var index = Array.FindIndex(AiAssistancePage.Providers, p => p.Id == providerId);
            _movingService = true;
            try
            {
                if (index >= 0) _provider.SelectedIndex = index;
                _model.Text = template.Model;
                _endpoint.Text = endpoint;
            }
            finally { _movingService = false; }

            SuggestName(template.Name);
            MoveTypedKey();
            UpdateProviderRows();
            UpdateTemplateHint();
        }

        private void UpdateTemplateHint()
        {
            var template = SelectedTemplate;
            ShowText(_templateHint,
                template == null
                    ? TemplateIdleHint
                    : template.Description + (template.NeedsKey ? " Get a key at " + template.KeyUrl + "." : string.Empty),
                template);
        }

        /// <summary>Names the agent after its service, unless the user gave it a name.</summary>
        private void SuggestName(string service)
        {
            var name = (_name.Text ?? string.Empty).Trim();
            if (name.Length > 0 && !string.Equals(name, _autoName, StringComparison.Ordinal)) return;
            _name.Text = UniqueName(service);
            _autoName = _name.Text;
            _namedAfterService = true;
            _nameError.Visibility = Visibility.Collapsed;
        }

        /// <summary><paramref name="name"/>, numbered when another agent has it ("Groq 2").</summary>
        private string UniqueName(string name)
        {
            bool Taken(string candidate)
            {
                foreach (var other in _siblings)
                {
                    if (string.Equals((other.Name ?? string.Empty).Trim(), candidate, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }

            if (!Taken(name)) return name;
            for (var n = 2; ; n++)
            {
                var candidate = name + " " + n.ToString(CultureInfo.InvariantCulture);
                if (!Taken(candidate)) return candidate;
            }
        }

        /// <summary>The key help: the selected service's key page as a link, then the general list.</summary>
        private void UpdateKeyHelp(AiProviderTemplate? service)
        {
            _keyHelpText.Inlines.Clear();
            if (service is { NeedsKey: true })
            {
                _keyHelpText.Inlines.Add(new System.Windows.Documents.Run(service.Name + ": "));
                _keyHelpText.Inlines.Add(KeyPageLink(service));
                _keyHelpText.Inlines.Add(new System.Windows.Documents.LineBreak());
                _keyHelpText.Inlines.Add(new System.Windows.Documents.LineBreak());
            }
            _keyHelpText.Inlines.Add(new System.Windows.Documents.Run(
                "How to get your API key:\n" +
                "  • Anthropic (Claude): console.anthropic.com → API Keys  —  example model: claude-sonnet-4-6\n" +
                "  • Google (Gemini): aistudio.google.com → Get API Key  —  example model: gemini-flash-latest\n" +
                "  • OpenAI: platform.openai.com → API Keys  —  example model: gpt-4o\n" +
                // Edit… has no template list (UI test 2026-12-29, SS-6).
                (IsNew ? "  • Groq, OpenRouter, DeepSeek, Mistral…: pick the service under Start from a template\n" : string.Empty) +
                "Keys are stored encrypted with Windows DPAPI and never written in plain text."));
        }

        /// <summary>Shows <paramref name="text"/>, with the address of <paramref name="service"/>'s key page in it as a link.</summary>
        private void ShowText(TextBlock block, string text, AiProviderTemplate? service)
        {
            block.Text = text;   // also what Text returns once the parts below replace it
            var at = service is { NeedsKey: true } ? text.IndexOf(service.KeyUrl, StringComparison.Ordinal) : -1;
            if (at < 0) return;
            block.Inlines.Clear();
            block.Inlines.Add(new System.Windows.Documents.Run(text.Substring(0, at)));
            block.Inlines.Add(KeyPageLink(service!));
            block.Inlines.Add(new System.Windows.Documents.Run(text.Substring(at + service!.KeyUrl.Length)));
        }

        private System.Windows.Documents.Hyperlink KeyPageLink(AiProviderTemplate service)
        {
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(service.KeyUrl))
            {
                NavigateUri = new Uri(service.KeyUrl),
                Foreground = _theme.FgAccent,
                FocusVisualStyle = FocusVisualStyles.HighStakes,
                ToolTip = "Open " + service.Name + "'s key page in the browser",
            };
            link.RequestNavigate += (_, e) => OpenLink(e.Uri);
            return link;
        }

        private static void OpenInBrowser(Uri uri)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                Log.Warning(ex, "AI agents: could not open the key page {Url}", uri.AbsoluteUri);
            }
        }

        // ── Show / Hide the key ──────────────────────────────────────────────────

        /// <summary>
        /// Show on an empty box puts the stored key in it — decrypted for this Windows user, only
        /// when it still belongs to the provider in the box. A key this machine cannot decrypt
        /// stays hidden (the notice above says so). Hide masks the box again.
        /// </summary>
        internal void ToggleKeyShown()
        {
            var show = _apiKey.Visibility != Visibility.Visible;
            if (show && (_apiKey.Text ?? string.Empty).Length == 0 && StoredKeyApplies && !Draft.KeyDecryptFailed)
            {
                var (plain, decrypted) = AiAgentTestFlow.UnwrapKeyForDisplay(_storedKey);
                if (decrypted && plain.Length > 0)
                {
                    _suppressEdits = true;   // a reveal is not an edit: no health reset
                    try { _apiKey.Text = plain; }
                    finally { _suppressEdits = false; }
                    _revealedKey = plain;
                    UpdateProviderRows();
                }
            }
            SetKeyShown(show);
        }

        /// <summary>A revealed key leaves the box once the provider or the custom server no longer owns it.</summary>
        private void DropRevealedKeyIfMoved()
        {
            if (_revealedKey == null) return;
            if (!string.Equals(_apiKey.Text ?? string.Empty, _revealedKey, StringComparison.Ordinal))
            {
                _revealedKey = null;   // the user typed over it: it is a typed key now
                return;
            }
            if (StoredKeyApplies) return;
            _revealedKey = null;
            _suppressEdits = true;
            try { _apiKey.Text = string.Empty; }
            finally { _suppressEdits = false; }
        }

        private void SetKeyShown(bool shown)
        {
            _apiKey.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            _keyMask.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
            _showKey.Content = shown ? "Hide" : "Show";
            AutomationProperties.SetName(_showKey, shown ? "Hide the API key" : "Show the API key");
        }

        private void SetKeyHelpOpen(bool open)
        {
            _keyHelp.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _keyHelpLink.Content = open ? "Hide help" : "Where do I get a key?";
            if (!open) return;
            _keyHelp.UpdateLayout();
            _keyHelp.BringIntoView();   // on a small screen the form scrolls
        }

        /// <summary>FR-032: V1–V3 on focus loss, against every other agent.</summary>
        private void ValidateNameOnFocusLoss()
        {
            var name = (_name.Text ?? string.Empty).Trim();
            string? error = null;
            if (name.Length == 0) error = "Name is required.";
            else if (name.Length > 40) error = "Name must be 40 characters or fewer.";
            else
            {
                foreach (var other in _siblings)
                {
                    if (string.Equals((other.Name ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Another agent is already named \"{name}\".";
                        break;
                    }
                }
            }
            _nameError.Text = error ?? string.Empty;
            _nameError.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// R10 (T086): a provider/model/key/endpoint edit returns the draft's health to
        /// <c>unknown</c> from any state. Only the status: the last check honestly happened.
        /// </summary>
        private void ResetHealthOnEdit()
        {
            if (_suppressEdits) return;
            _edits++;
            if (Draft.Health != null &&
                !string.Equals(Draft.Health.Status, AgentHealthStatus.Unknown, StringComparison.OrdinalIgnoreCase))
            {
                Draft.Health.Status = AgentHealthStatus.Unknown;
            }
        }

        // ── Test connection ──────────────────────────────────────────────────────

        private const string TestIdleText = "Sends one short prompt with the values above. Nothing is saved.";

        /// <summary>The refusal and the test outcome name a service and link to its key page: they leave with it.</summary>
        private void ClearMessagesIfMoved()
        {
            var service = CurrentService;
            if (service.Provider == _messagesFor.Provider && AiProviderTemplates.SameServer(service.Endpoint, _messagesFor.Endpoint)) return;
            _messagesFor = service;
            _error.Text = string.Empty;
            _error.Visibility = Visibility.Collapsed;
            if (!_testing) ShowTestText(TestIdleText);
        }

        /// <summary>
        /// FR-054: tests what is in the boxes — the typed key, else the stored key when it still
        /// belongs to the provider. Records the outcome on the draft (it reaches the list on OK).
        /// </summary>
        internal async Task RunProviderTestAsync()
        {
            var providerId = SelectedProviderId;
            var refusal = AiAgentTestFlow.LocalRefusal(providerId, SelectedProviderDisplay, _model.Text, _endpoint.Text);
            if (refusal != null)
            {
                ShowTestOutcome(false, refusal);
                return;
            }

            var keyText = KeyToUse;
            if (keyText.Length == 0 && StoredKeyApplies)
                keyText = AiAgentTestFlow.UnwrapKeyForDisplay(_storedKey).Display;
            var request = AiProviderTestRunner.BuildRequest(_provider.SelectedItem as string, _model.Text, keyText, _endpoint.Text, _name.Text);

            var edits = _edits;
            _testing = true;
            _testButton.IsEnabled = false;
            _testButton.Content = "Testing…";
            ShowTestText("Testing the connection…");
            try
            {
                var (success, message, latencyMs) = await AiAgentTestFlow.RunAsync(request, _timeoutSeconds());
                if (edits != _edits)
                {
                    ShowTestText("The values changed during the test. Test again.");   // the answer is about the old ones
                    return;
                }
                ShowTestOutcome(success, message);
                AiAgentTestFlow.RecordHealth(Draft, success, message, latencyMs);
            }
            finally
            {
                _testing = false;
                _testButton.IsEnabled = true;
                _testButton.Content = "Test connection";
            }
        }

        private void ShowTestOutcome(bool success, string message)
        {
            _testResult.Text = message;
            _testResult.Foreground = success ? _successBrush : _failureBrush;
        }

        private void ShowTestText(string text)
        {
            _testResult.Text = text;
            _testResult.Foreground = _idleBrush;
        }

        private static Button MakeLinkButton(PageTheme theme, string text)
        {
            var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            var button = new Button
            {
                Content = text,
                Foreground = theme.FgAccent,
                Background = theme.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                FontSize = 11.5,
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                FocusVisualStyle = FocusVisualStyles.HighStakes,
                Template = template,
            };
            AutomationProperties.SetName(button, text);
            return button;
        }
    }

    /// <summary>
    /// The test flow shared by the agent editor (the values being typed) and the page's Test
    /// button (the selected agent as it stands): the two local refusals (T087/FR-056), the IPC
    /// round trip with its stopwatch, the health record (FR-053/T085) and the key unwrap.
    /// </summary>
    internal static class AiAgentTestFlow
    {
        /// <summary>
        /// Test seam (US5, T084): when set, tests send through this accessor instead of
        /// <see cref="EngineRpcClientAccessor.Instance"/>. Production code never sets it.
        /// </summary>
        internal static IRpcClientAccessor? TestRpcAccessor { get; set; }

        /// <summary>
        /// T087/FR-056: the causes determinable without sending anything — a missing endpoint
        /// for a provider that requires one (V9), and a first-party model whose family
        /// contradicts the provider (V7). Null when nothing refuses locally.
        /// </summary>
        internal static string? LocalRefusal(string providerId, string providerDisplay, string? model, string? endpoint)
        {
            if (providerId.Length == 0) return null;   // the runner's own "Select an AI provider first."

            if (AiAgentResolver.RequiresEndpoint(providerId) && (endpoint ?? string.Empty).Trim().Length == 0)
            {
                return $"Endpoint is required for {providerDisplay} — fill in the Endpoint URL before testing.";
            }

            if (providerId == AiProviderIds.Anthropic || providerId == AiProviderIds.OpenAI ||
                providerId == AiProviderIds.Gemini || providerId == AiProviderIds.Kimi)
            {
                var trimmed = (model ?? string.Empty).Trim();
                var family = AiModelFamily.Detect(trimmed);
                if (family != null && family != providerId)
                    return $"Model \"{trimmed}\" is a {family} model, not a {providerId} model.";
            }
            return null;
        }

        /// <summary>Sends the request; the round trip is measured here. Never throws.</summary>
        internal static async Task<(bool Success, string Message, int LatencyMs)> RunAsync(
            AiProviderTestRequest request, int timeoutSeconds)
        {
            // The wait budget follows the dialog's CURRENT timeout, not the saved config.
            var waitSettings = new AppSettings();
            waitSettings.Ai.Timeout = timeoutSeconds;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (success, message) = await AiProviderTestRunner.RunAsync(
                TestRpcAccessor ?? EngineRpcClientAccessor.Instance, request, waitSettings);
            sw.Stop();
            return (success, message, (int)sw.ElapsedMilliseconds);
        }

        /// <summary>
        /// FR-053 (T085): status, check time and the user-facing message capped at 500 chars
        /// (never built from the key — V24). LatencyMs records the last SUCCESSFUL round trip;
        /// a failure writes 0 (E2).
        /// </summary>
        internal static void RecordHealth(AiAgent? agent, bool success, string message, int latencyMs)
        {
            if (agent == null) return;
            agent.Health ??= new AgentHealth();
            agent.Health.Status = success ? AgentHealthStatus.Ready : AgentHealthStatus.Failed;
            agent.Health.CheckedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            agent.Health.LatencyMs = success ? Math.Max(latencyMs, 1) : 0;
            agent.Health.Message = message.Length <= 500 ? message : message.Substring(0, 500);
        }

        /// <summary>
        /// Legacy plaintext passes through; a wrapped blob this Windows user cannot decrypt
        /// returns <c>Decrypted = false</c> with an empty value. Nothing stored is not a failure.
        /// </summary>
        internal static (string Display, bool Decrypted) UnwrapKeyForDisplay(string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return (string.Empty, true);
            if (!ApiKeyProtector.IsProtected(stored)) return (stored!, true);
            try
            {
                return (ApiKeyProtector.Unprotect(stored), true);
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                Log.Warning(ex, "AI agents: a stored API key could not be decrypted; the user must re-enter it");
                return (string.Empty, false);
            }
        }
    }
}
