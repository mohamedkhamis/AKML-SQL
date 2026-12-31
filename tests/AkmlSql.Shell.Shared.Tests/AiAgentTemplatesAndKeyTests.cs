#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using AkmlSql.Core.Config;
using AkmlSql.Shell.Shared.Dialogs.Pages;
using AkmlSql.Shell.Shared.Ui.Theme;
using Xunit;
using static AkmlSql.Shell.Shared.Tests.AiPageTestKit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// 2026-12 (owner request) — the SSMS agent dialog: Add… starts from a template (Groq,
    /// OpenRouter… saved as the Custom provider on their base URL, the list naming the service),
    /// and Show on an empty key box puts the stored key in it. A revealed key saved unchanged keeps
    /// the stored value byte for byte; a provider or server change takes it out of the box; a key
    /// this machine cannot decrypt is never revealed.
    /// </summary>
    public class AiAgentTemplatesAndKeyTests
    {
        private static int TemplateIndex(string id)
            => AiProviderTemplates.All.ToList().FindIndex(t => t.Id == id) + 1;   // 0 is "(Choose a template)"

        private static int ProviderIndex(string id)
            => Array.FindIndex(AiAssistancePage.Providers, p => p.Id == id);

        private static AiAgentEditor NewEditor(params AiAgent[] siblings)
        {
            var draft = new AiAgent
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = AiAgentResolver.SuggestName(siblings),
                Enabled = true,
            };
            return new AiAgentEditor(PageTheme.Light, draft, siblings, isNew: true, () => 30);
        }

        private static FrameworkElement TemplateRow(AiAgentEditor editor)
            => (FrameworkElement)((FrameworkElement)editor.TemplateCombo.Parent).Parent;

        // ── Templates ─────────────────────────────────────────────────────────────

        [StaFact]
        public void Adding_from_the_groq_template_saves_a_custom_agent_the_list_names_groq()
        {
            var (dialog, controls) = BuildPage(new AppSettings());
            AcceptNextEditor(controls, e =>
            {
                Assert.Equal(Visibility.Visible, TemplateRow(e).Visibility);
                Assert.Equal(AiAgentEditor.NoTemplate, e.TemplateCombo.SelectedItem);

                e.TemplateCombo.SelectedIndex = TemplateIndex("groq");

                Assert.Equal(ProviderIndex(AiProviderIds.Custom), e.ProviderCombo.SelectedIndex);
                Assert.Equal("llama-3.3-70b-versatile", e.ModelBox.Text);
                Assert.Equal("https://api.groq.com/openai/v1", e.EndpointBox.Text);
                Assert.Equal("Groq", e.NameBox.Text);
                Assert.Contains("https://console.groq.com/keys", e.TemplateHint.Text);
                e.KeyBox.Text = "gsk-secret";
            });

            controls.TryAddAgent();

            var saved = Assert.Single(dialog.GetSettings().Ai.Agents);
            Assert.Equal(AiProviderIds.Custom, saved.Provider);
            Assert.Equal("Groq", saved.Name);
            Assert.Equal("https://api.groq.com/openai/v1", saved.Endpoint);
            Assert.Equal("gsk-secret", ApiKeyProtector.Unprotect(saved.ApiKey));
            Assert.Contains("Groq", RowTexts(controls.ListView.List, 0));
            Assert.Equal("Groq", AiAgentListView.ProviderLabel(saved));
        }

        [StaFact]
        public void A_known_service_on_the_custom_provider_refuses_OK_without_a_key()
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("openrouter");

            var error = editor.TryAccept();

            Assert.NotNull(error);
            Assert.Contains("OpenRouter needs an API key", error);
        }

        [StaFact]
        public void An_unknown_custom_server_needs_no_key()
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("local-openai");
            editor.ModelBox.Text = "qwen2.5-coder";

            Assert.Null(editor.TryAccept());
            Assert.Equal("http://localhost:8000/v1", editor.Draft.Endpoint);
            Assert.Equal(string.Empty, editor.Draft.ApiKey);
        }

        [StaFact]
        public void Kimi_keeps_its_own_provider_and_standard_endpoint_in_ssms()
        {
            var editor = NewEditor();

            editor.TemplateCombo.SelectedIndex = TemplateIndex("kimi");

            Assert.Equal(ProviderIndex(AiProviderIds.Kimi), editor.ProviderCombo.SelectedIndex);
            Assert.Equal("kimi-latest", editor.ModelBox.Text);
            Assert.Equal(string.Empty, editor.EndpointBox.Text);
        }

        [StaFact]
        public void A_template_renames_only_a_name_it_or_Add_suggested()
        {
            var editor = NewEditor(MakeAgent("Groq"));
            Assert.Equal("Agent 1", editor.NameBox.Text);

            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            Assert.Equal("Groq 2", editor.NameBox.Text);      // "Groq" is taken
            editor.TemplateCombo.SelectedIndex = TemplateIndex("deepseek");
            Assert.Equal("DeepSeek", editor.NameBox.Text);    // still a suggested name
            editor.NameBox.Text = "My model";
            editor.TemplateCombo.SelectedIndex = TemplateIndex("mistral");
            Assert.Equal("My model", editor.NameBox.Text);    // the user's own name stays
        }

        [StaFact]
        public void Edit_hides_the_template_list()
        {
            var editor = EditorFor(MakeAgent("Claude"));
            Assert.Equal(Visibility.Collapsed, TemplateRow(editor).Visibility);
        }

        [StaFact]
        public void The_key_help_links_the_services_key_page()
        {
            var editor = EditorFor(MakeAgent("Groq", provider: "custom", model: "m", apiKey: "gsk", endpoint: "https://api.groq.com/openai/v1"));

            var link = editor.KeyHelpText.Inlines.OfType<Hyperlink>().Single();
            Assert.Equal(new Uri("https://console.groq.com/keys"), link.NavigateUri);
        }

        // ── Show the stored key ───────────────────────────────────────────────────

        [StaFact]
        public void Show_puts_the_stored_key_in_the_box()
        {
            var editor = EditorFor(MakeAgent("Claude", apiKey: "sk-stored"));
            Assert.Equal(string.Empty, editor.KeyBox.Text);

            Click(editor.ShowKeyButton);

            Assert.Equal("sk-stored", editor.KeyBox.Text);
            Assert.Equal("sk-stored", editor.KeyMask.Password);
            Assert.Equal(Visibility.Visible, editor.KeyBox.Visibility);
            Assert.Contains("This is the stored key", editor.KeyHint.Text);

            Click(editor.ShowKeyButton);   // Hide masks it again; the text stays for OK
            Assert.Equal(Visibility.Collapsed, editor.KeyBox.Visibility);
            Assert.Equal("sk-stored", editor.KeyBox.Text);
        }

        [StaFact]
        public void A_revealed_key_saved_unchanged_keeps_the_stored_value_exactly()
        {
            var agent = MakeAgent("Claude", apiKey: "sk-stored");
            var blob = agent.ApiKey;
            var (dialog, controls) = BuildPage(SettingsWith(agent));

            AcceptNextEditor(controls, e =>
            {
                Click(e.ShowKeyButton);
                Assert.Equal("sk-stored", e.KeyBox.Text);
                e.ModelBox.Text = "claude-opus-4-8";
            });
            controls.TryEditSelectedAgent();

            var saved = dialog.GetSettings().Ai.Agents[0];
            Assert.Equal(blob, saved.ApiKey);   // not re-wrapped
            Assert.Equal("claude-opus-4-8", saved.Model);
        }

        [StaFact]
        public void A_revealed_key_typed_over_is_saved_as_the_new_key()
        {
            var (dialog, controls) = BuildPage(SettingsWith(MakeAgent("Claude", apiKey: "sk-stored")));

            AcceptNextEditor(controls, e =>
            {
                Click(e.ShowKeyButton);
                e.KeyBox.Text = "sk-replaced";
            });
            controls.TryEditSelectedAgent();

            Assert.Equal("sk-replaced", ApiKeyProtector.Unprotect(dialog.GetSettings().Ai.Agents[0].ApiKey));
        }

        [StaFact]
        public void A_revealed_key_leaves_the_box_when_the_provider_changes()
        {
            var editor = EditorFor(MakeAgent("Claude", apiKey: "sk-anthropic"));
            Click(editor.ShowKeyButton);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Contains("belongs to the previous provider", editor.KeyHint.Text);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Anthropic);   // back: Show reveals it again
            Click(editor.ShowKeyButton);
            Click(editor.ShowKeyButton);
            Assert.Equal("sk-anthropic", editor.KeyBox.Text);
        }

        [StaFact]
        public void A_key_this_machine_cannot_decrypt_is_never_revealed()
        {
            var agent = MakeAgent("Bad");
            agent.ApiKey = "dpapi:" + Convert.ToBase64String(new byte[64]);
            agent.KeyDecryptFailed = true;
            var editor = EditorFor(agent);

            Click(editor.ShowKeyButton);

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal(agent.ApiKey, editor.Draft.ApiKey);   // the stored value is kept, as before
        }

        // ── A custom endpoint's key belongs to its server ──────────────────────────

        [StaFact]
        public void A_custom_key_is_kept_on_the_same_server_and_dropped_for_another()
        {
            var agent = MakeAgent("Groq", provider: "custom", model: "llama-3.3-70b-versatile", apiKey: "gsk", endpoint: "https://api.groq.com/openai/v1");
            var editor = EditorFor(agent);
            Assert.Contains("A key is stored", editor.KeyHint.Text);

            editor.EndpointBox.Text = "https://api.groq.com/openai/v1/";
            Assert.Null(editor.TryAccept());
            Assert.Equal(agent.ApiKey, editor.Draft.ApiKey);

            editor.EndpointBox.Text = "https://openrouter.ai/api/v1";
            Assert.Contains("previous endpoint's server", editor.KeyHint.Text);
            var error = editor.TryAccept();
            Assert.NotNull(error);
            Assert.Contains("OpenRouter needs an API key", error);
        }

        // ── UI test 2026-12-29 ────────────────────────────────────────────────────

        /// <summary>SS-2: a key typed for one service never goes to another one a template puts in the form.</summary>
        [StaFact]
        public void A_typed_key_leaves_the_box_when_a_template_changes_the_service()
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            editor.KeyBox.Text = "gsk-typed";

            editor.TemplateCombo.SelectedIndex = TemplateIndex("openrouter");

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Equal(string.Empty, editor.KeyMask.Password);
            Assert.Contains("Groq", editor.KeyHint.Text);          // what happened…
            Assert.Contains("OpenRouter", editor.KeyHint.Text);    // …and what to do
            Assert.Contains("OpenRouter needs an API key", editor.TryAccept());

            editor.KeyBox.Text = "sk-or";
            Assert.DoesNotContain("Groq", editor.KeyHint.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal("sk-or", ApiKeyProtector.Unprotect(editor.Draft.ApiKey));
        }

        /// <summary>SS-2: the same key by the other route — the Provider box.</summary>
        [StaTheory]
        [InlineData(AiProviderIds.Kimi)]
        [InlineData(AiProviderIds.OpenAI)]
        [InlineData(AiProviderIds.Ollama)]
        public void A_typed_key_leaves_the_box_when_the_provider_changes(string provider)
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            editor.KeyMask.Password = "gsk-typed";                 // as typed into the masked box

            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);
            editor.TryAccept();

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Equal(string.Empty, editor.KeyMask.Password);
            Assert.Equal(string.Empty, editor.Draft.ApiKey);
        }

        [StaFact]
        public void A_key_typed_before_any_service_was_chosen_stays()
        {
            var editor = NewEditor();
            editor.KeyBox.Text = "gsk-typed";

            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");

            Assert.Equal("gsk-typed", editor.KeyBox.Text);
            Assert.Null(editor.TryAccept());
        }

        [StaFact]
        public void A_typed_key_stays_while_the_endpoint_is_typed()
        {
            var editor = NewEditor();
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Custom);
            editor.KeyBox.Text = "sk-mine";
            editor.EndpointBox.Text = "https://llm.example.com/v1";
            editor.EndpointBox.Text = "https://llm.example.org/v1";
            editor.ModelBox.Text = "m";

            Assert.Equal("sk-mine", editor.KeyBox.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal("sk-mine", ApiKeyProtector.Unprotect(editor.Draft.ApiKey));
        }

        /// <summary>SS-3: the Provider box changed by hand after a template takes the template's values with it.</summary>
        [StaTheory]
        [InlineData(AiProviderIds.Kimi, "kimi-latest", "", "Kimi (Moonshot)")]
        [InlineData(AiProviderIds.Azure, "", "", "Azure OpenAI")]
        [InlineData(AiProviderIds.Anthropic, "claude-sonnet-4-6", "", "Anthropic (Claude)")]
        [InlineData(AiProviderIds.OpenAI, "gpt-4o", "", "OpenAI")]
        [InlineData(AiProviderIds.Gemini, "gemini-flash-latest", "", "Google Gemini")]
        [InlineData(AiProviderIds.Ollama, "llama3.1:8b", "http://localhost:11434", "Ollama")]
        [InlineData(AiProviderIds.LmStudio, "", "http://localhost:1234/v1", "LM Studio")]
        public void Changing_the_provider_after_a_template_takes_the_new_providers_values(
            string provider, string model, string endpoint, string name)
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");

            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);

            Assert.Equal(model, editor.ModelBox.Text);
            Assert.Equal(endpoint, editor.EndpointBox.Text);
            Assert.Equal(name, editor.NameBox.Text);
            Assert.Equal(AiAgentEditor.NoTemplate, editor.TemplateCombo.SelectedItem);   // Groq can be picked again
            Assert.DoesNotContain("groq", editor.TemplateHint.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(editor.KeyHelpText.Inlines.OfType<Hyperlink>(), l => l.NavigateUri.Host.Contains("groq"));

            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            Assert.Equal("https://api.groq.com/openai/v1", editor.EndpointBox.Text);
            Assert.Equal("llama-3.3-70b-versatile", editor.ModelBox.Text);
            Assert.Equal("Groq", editor.NameBox.Text);
        }

        [StaFact]
        public void Changing_the_provider_twice_leaves_nothing_of_the_one_in_between()
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("ollama");
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.LmStudio);
            Assert.Equal("http://localhost:1234/v1", editor.EndpointBox.Text);
            Assert.Equal(string.Empty, editor.ModelBox.Text);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Custom);
            Assert.Equal(string.Empty, editor.EndpointBox.Text);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);
            Assert.Equal("gpt-4o", editor.ModelBox.Text);
            Assert.Equal("OpenAI", editor.NameBox.Text);
        }

        [StaFact]
        public void Changing_the_provider_keeps_what_the_user_typed()
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            editor.NameBox.Text = "Reports";
            editor.ModelBox.Text = "my-deployment";
            editor.EndpointBox.Text = "https://contoso.openai.azure.com";

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Azure);

            Assert.Equal("Reports", editor.NameBox.Text);
            Assert.Equal("my-deployment", editor.ModelBox.Text);
            Assert.Equal("https://contoso.openai.azure.com", editor.EndpointBox.Text);
        }

        [StaFact]
        public void Passing_another_provider_on_the_way_back_keeps_the_saved_agents_values()
        {
            // The arrow keys change the Provider box one entry at a time.
            var agent = MakeAgent("Groq", provider: "custom", model: "llama-3.1-8b-instant", apiKey: "gsk", endpoint: "https://api.groq.com/openai/v1");
            var editor = EditorFor(agent);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.LmStudio);
            Assert.Equal("http://localhost:1234/v1", editor.EndpointBox.Text);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Kimi);
            Assert.Equal(string.Empty, editor.EndpointBox.Text);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Custom);

            Assert.Equal("https://api.groq.com/openai/v1", editor.EndpointBox.Text);
            Assert.Equal("llama-3.1-8b-instant", editor.ModelBox.Text);
            Assert.Equal("Groq", editor.NameBox.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal(agent.ApiKey, editor.Draft.ApiKey);
        }

        /// <summary>
        /// SS-2: the arrow keys pass other providers on the way, so a key typed to replace the stored one is
        /// back when its service is. Lost without a word, OK kept the old key.
        /// </summary>
        [StaTheory]
        [InlineData(AiProviderIds.OpenAI, "gpt-4o", "", AiProviderIds.Kimi)]
        [InlineData(AiProviderIds.Custom, "llama-3.3-70b-versatile", "https://api.groq.com/openai/v1", AiProviderIds.Kimi)]
        [InlineData(AiProviderIds.OpenAI, "gpt-4o", "", AiProviderIds.Ollama)]
        public void A_typed_replacement_key_is_back_when_its_service_is(string provider, string model, string endpoint, string other)
        {
            var editor = EditorFor(MakeAgent("Mine", provider, model, "old-key", endpoint));
            editor.KeyMask.Password = "new-key";
            Assert.Contains("replaces the stored one", editor.KeyHint.Text);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(other);
            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.StartsWith("The key you typed was for ", editor.KeyHint.Text);
            if (editor.KeyRow.Visibility == Visibility.Visible) editor.KeyBox.Text = "key-for-the-other";
            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);

            Assert.Equal("new-key", editor.KeyBox.Text);
            Assert.Equal("new-key", editor.KeyMask.Password);
            Assert.Contains("replaces the stored one", editor.KeyHint.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal("new-key", ApiKeyProtector.Unprotect(editor.Draft.ApiKey));

            editor.KeyBox.Text = string.Empty;   // emptied by hand: it does not come back again, the stored key applies
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Gemini);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);
            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Contains("A key is stored", editor.KeyHint.Text);
        }

        /// <summary>SS-2: with a stored key too, the hint tells that a key typed for another service is gone.</summary>
        [StaFact]
        public void The_hint_tells_of_a_removed_key_beside_a_stored_one()
        {
            var editor = EditorFor(MakeAgent("Mine", AiProviderIds.OpenAI, "gpt-4o", "old-key"));
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Kimi);
            editor.KeyBox.Text = "sk-kimi";

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.Equal("The key you typed was for Kimi (Moonshot) and is removed. " +
                         "A key is stored. Leave this empty to keep it, or click Show to see it.", editor.KeyHint.Text);
        }

        /// <summary>SS-2: a cleared Endpoint box or "(None)" in between does not make a Groq key anyone's.</summary>
        [StaTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_typed_key_keeps_its_service_while_the_form_names_none(bool byNone)
        {
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            editor.KeyBox.Text = "gsk-typed";
            if (byNone) editor.ProviderCombo.SelectedIndex = 0;
            editor.EndpointBox.Text = "h";           // typing an address passes text that names no server
            editor.EndpointBox.Text = string.Empty;
            Assert.Equal("gsk-typed", editor.KeyBox.Text);

            if (byNone) editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);
            else editor.TemplateCombo.SelectedIndex = TemplateIndex("openrouter");

            Assert.Equal(string.Empty, editor.KeyBox.Text);
            Assert.StartsWith("The key you typed was for Groq and is removed.", editor.KeyHint.Text);
            Assert.NotNull(editor.TryAccept());

            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            Assert.Equal("gsk-typed", editor.KeyBox.Text);
        }

        /// <summary>A local provider has no key box, so a key that names no service yet passes it by.</summary>
        [StaFact]
        public void A_key_typed_before_any_service_does_not_become_a_local_providers()
        {
            var editor = NewEditor();
            editor.KeyBox.Text = "sk-typed";
            editor.TemplateCombo.SelectedIndex = TemplateIndex("ollama");
            Assert.Null(editor.TryAccept());
            Assert.Equal(string.Empty, editor.Draft.ApiKey);   // nobody sees the key box: it is not saved
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);

            Assert.Equal("sk-typed", editor.KeyBox.Text);
            Assert.DoesNotContain("Ollama", editor.KeyHint.Text);
        }

        /// <summary>The notice about a stored key that cannot be read shows only while that key is the agent's.</summary>
        [StaFact]
        public void The_unreadable_key_notice_follows_the_service_and_the_typed_key()
        {
            var agent = MakeAgent("Mine", AiProviderIds.OpenAI, "gpt-4o");
            agent.ApiKey = "dpapi:" + Convert.ToBase64String(new byte[64]);
            agent.KeyDecryptFailed = true;
            var editor = EditorFor(agent);
            Assert.Equal(Visibility.Visible, editor.KeyNotice.Visibility);

            editor.KeyBox.Text = "new-key";
            Assert.Equal(Visibility.Collapsed, editor.KeyNotice.Visibility);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.Kimi);
            Assert.Equal(Visibility.Collapsed, editor.KeyNotice.Visibility);   // Kimi has no stored key to keep
            Assert.NotNull(editor.TryAccept());

            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);
            Assert.Equal("new-key", editor.KeyBox.Text);
            editor.KeyBox.Text = string.Empty;
            Assert.Equal(Visibility.Visible, editor.KeyNotice.Visibility);
            Assert.Contains("this machine cannot read", editor.KeyHint.Text);
            Assert.Null(editor.TryAccept());
            Assert.Equal(agent.ApiKey, editor.Draft.ApiKey);
            Assert.True(editor.Draft.KeyDecryptFailed);
        }

        /// <summary>SS-3: the saved agent's own values are never another provider's, also when they look like a default.</summary>
        [StaTheory]
        [InlineData(AiProviderIds.Azure, "gpt-4o", "https://contoso.openai.azure.com", AiProviderIds.Kimi)]
        [InlineData(AiProviderIds.Azure, "gpt-4o", "https://contoso.openai.azure.com", AiProviderIds.Ollama)]
        [InlineData(AiProviderIds.Custom, "gpt-4o", "https://gw.example.com/v1", AiProviderIds.Azure)]
        [InlineData(AiProviderIds.Custom, "claude-sonnet-4-6", "https://gw.example.com/v1", AiProviderIds.Ollama)]
        [InlineData(AiProviderIds.LmStudio, "llama3.1:8b", "http://localhost:1234/v1", AiProviderIds.Ollama)]
        [InlineData(AiProviderIds.Ollama, "qwen2.5-coder", "http://gpu-box:11434", AiProviderIds.LmStudio)]
        public void Going_back_to_the_saved_provider_brings_its_values_back(string provider, string model, string endpoint, string other)
        {
            var agent = MakeAgent("Mine", provider, model, "k", endpoint);
            var editor = EditorFor(agent);

            editor.ProviderCombo.SelectedIndex = ProviderIndex(other);
            Assert.NotEqual(endpoint, editor.EndpointBox.Text);
            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);

            Assert.Equal((model, endpoint), (editor.ModelBox.Text, editor.EndpointBox.Text));
            Assert.Null(editor.TryAccept());
            Assert.Equal(agent.ApiKey, editor.Draft.ApiKey);
        }

        /// <summary>SS-3: a Kimi key must not go to the Azure resource of the agent that is being changed.</summary>
        [StaTheory]
        [InlineData(AiProviderIds.Kimi, "")]
        [InlineData(AiProviderIds.Ollama, "http://localhost:11434")]
        [InlineData(AiProviderIds.Custom, "")]
        public void The_saved_address_does_not_move_to_another_provider(string provider, string endpoint)
        {
            var editor = EditorFor(MakeAgent("Mine", AiProviderIds.Azure, "gpt-4o", "old", "https://contoso.openai.azure.com"));

            editor.ProviderCombo.SelectedIndex = ProviderIndex(provider);
            Assert.Equal(endpoint, editor.EndpointBox.Text);

            editor.EndpointBox.Text = "https://typed.example.com/v1";   // an address typed in this window stays
            editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);
            Assert.Equal("https://typed.example.com/v1", editor.EndpointBox.Text);
        }

        /// <summary>A refusal and a test outcome name a service: they leave with it.</summary>
        [StaTheory]
        [InlineData("template")]
        [InlineData("provider")]
        [InlineData("endpoint")]
        public void A_refusal_and_a_test_outcome_leave_with_their_service(string by)
        {
            var editor = NewEditor();
            var idle = (editor.TestResult.Text, editor.TestResult.Foreground);
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            Assert.NotNull(editor.TryAccept());
            editor.TestResult.Text = "Connection succeeded \u2014 Groq answered in 5 ms using model 'x'.";
            editor.TestResult.Foreground = System.Windows.Media.Brushes.Green;

            editor.EndpointBox.Text += "/";        // still Groq
            editor.NameBox.Text = "Mine";
            Assert.Equal(Visibility.Visible, editor.ErrorLine.Visibility);
            Assert.Contains("Groq", editor.TestResult.Text);

            if (by == "template") editor.TemplateCombo.SelectedIndex = TemplateIndex("openrouter");
            else if (by == "provider") editor.ProviderCombo.SelectedIndex = ProviderIndex(AiProviderIds.OpenAI);
            else editor.EndpointBox.Text = "https://openrouter.ai/api/v1";

            Assert.Equal(Visibility.Collapsed, editor.ErrorLine.Visibility);
            Assert.Equal(string.Empty, editor.ErrorLine.Text);
            Assert.Equal(idle, (editor.TestResult.Text, editor.TestResult.Foreground));
        }

        /// <summary>SS-6: Edit… has no template list, so its key help must not send anyone there.</summary>
        [StaFact]
        public void The_key_help_names_the_template_list_only_where_it_is_shown()
        {
            static string Help(AiAgentEditor e) => new TextRange(e.KeyHelpText.ContentStart, e.KeyHelpText.ContentEnd).Text;

            Assert.Contains("Start from a template", Help(NewEditor()));
            var edit = Help(EditorFor(MakeAgent("Claude")));
            Assert.DoesNotContain("template", edit);
            Assert.Contains("console.anthropic.com", edit);
        }

        /// <summary>SS-7: the address of the key page is a link in the template hint and in the refusal too.</summary>
        [StaFact]
        public void The_address_of_the_key_page_is_a_link_in_the_hint_and_in_the_refusal()
        {
            var keys = new Uri("https://console.groq.com/keys");
            var editor = NewEditor();
            editor.TemplateCombo.SelectedIndex = TemplateIndex("groq");
            Assert.Equal(keys, Assert.Single(editor.TemplateHint.Inlines.OfType<Hyperlink>()).NavigateUri);
            Assert.EndsWith("Get a key at https://console.groq.com/keys.", editor.TemplateHint.Text);

            Assert.Equal("Groq needs an API key. Create one at https://console.groq.com/keys.", editor.TryAccept());
            Assert.Equal(keys, Assert.Single(editor.ErrorLine.Inlines.OfType<Hyperlink>()).NavigateUri);
            Assert.Equal("Groq needs an API key. Create one at https://console.groq.com/keys.", editor.ErrorLine.Text);

            var opened = new System.Collections.Generic.List<Uri>();
            editor.OpenLink = opened.Add;   // no browser
            foreach (var block in new[] { editor.TemplateHint, editor.ErrorLine, editor.KeyHelpText })
                block.Inlines.OfType<Hyperlink>().Single().DoClick();
            Assert.Equal(new[] { keys, keys, keys }, opened);

            editor.ProviderCombo.SelectedIndex = 0;
            Assert.Equal("Choose a provider.", editor.TryAccept());
            Assert.Empty(editor.ErrorLine.Inlines.OfType<Hyperlink>());
            Assert.Empty(editor.TemplateHint.Inlines.OfType<Hyperlink>());
        }
    }
}
