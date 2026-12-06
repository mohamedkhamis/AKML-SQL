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
    }
}
