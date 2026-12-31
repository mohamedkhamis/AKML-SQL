# AI Assistance

AKML SQL can use an AI model of your choice to write, explain, fix, and tune SQL. Every AI suggestion is shown for review first — nothing is applied or executed without your confirmation.

## What it can do

- **Text-to-SQL** — describe the query in plain English and get schema-correct SQL to review and accept.
- **Explain** — a plain-English breakdown of the selected query: purpose, step-by-step logic, and performance notes.
- **Fix** — when a query fails, get a suggested correction as a diff, grounded in the actual schema.
- **Optimize** — suggestions for a slow query, split into safe one-click changes and changes to review.
- **Index Analysis** — index recommendations with ready-to-run `CREATE INDEX` scripts you can copy.
- **Chat** — a multi-turn conversation about your schema and queries, with apply buttons next to suggested code changes.
- **Ghost Text** — inline autocomplete suggestions that appear grayed-out as you type; accept them with a key press.

All of these are available from the AKML SQL menu and the editor right-click menu.

## Supported providers

- OpenAI
- Anthropic (Claude)
- Google Gemini
- Azure OpenAI
- Kimi (Moonshot)
- Ollama (local models)
- LM Studio (local models)
- Any service with an OpenAI-compatible API (the **Custom** provider), with ready-made templates for Groq, OpenRouter, DeepSeek, Mistral AI, xAI (Grok), Together AI, Fireworks AI, Cerebras, Perplexity and Qwen (Alibaba Cloud), and for a local vLLM or llama.cpp server

Configure your provider and API key in **AKML SQL** -> **Options…** -> **AI assistance** — the **Test connection** button there verifies the provider, model, endpoint and key before you save. Ollama and LM Studio run on your own machine, so no data leaves it. Kimi defaults to the international endpoint (`api.moonshot.ai`); for the mainland-China service, set the endpoint to `https://api.moonshot.cn/v1`.

### Start from a template

When you add an agent, pick a service under **Start from a template**. The template fills in the provider, a model to start from and the endpoint, and names the agent after the service. You can change any of them before you save. A template for a cloud service also links to the page where you create its API key.

The OpenAI-compatible services are saved as the **Custom** provider with the service's base URL as the endpoint, for example `https://api.groq.com/openai/v1`. Requests go to that URL followed by `/chat/completions`. A Custom agent that points at another service works the same way. Enter that service's base URL and a model it offers.

The web edition has the same templates under **Settings** › **AI assistance** › **+ Add agent**. There, requests go straight from your browser to the service. OpenAI and Azure OpenAI do not accept such calls, so their templates say **desktop only**. The services of all other templates do. Another server must allow calls from the AKML SQL page (CORS). It must use `https://`, unless it runs on your own computer.

If you set the privacy mode to **Fully local** in the web edition, only an agent that runs on your own computer can be active: Ollama, LM Studio, or a Custom agent whose endpoint is on `localhost` (such as vLLM or llama.cpp).

## Where your API keys live

Keys are wrapped (encrypted) at rest with Windows DPAPI, scoped to your Windows user account. Inside `config.json` they appear only as encrypted `dpapi:` blobs — never plaintext — and they are never written to log files.

To see a stored key, edit the agent and click **Show** next to the empty key box. The key appears in the box. Leave it as it is to keep it, or type over it to replace it. In the web edition, the agent's details also have **Show**, with **Copy** and **Hide**. A key stays with its provider. For a Custom agent, it also stays with its server: if you change either one, enter a key for the new one. In SSMS this includes a key you have just typed: picking another template or provider takes it out of the box, and it is back when you return to its service. Typing in the Endpoint URL box does not remove it, so check the key when you change the address by hand.

In the web edition, **Settings** › **Export…** writes your agents to the file without their keys. If an agent's address holds a key, after `?` or before `@`, that part is left out too, and AKML SQL tells you which agent it is. A key in the path of an address cannot be told apart from the rest of it: it stays in the file, and AKML SQL names the agent when the path has a long code in it. **Import…** adds agents until the list holds 20 and names the ones it left out. If the file has another address for an agent, that address replaces yours, and AKML SQL tells you when a part that can hold a key went with it. If an imported agent uses another service than the key stored for it, the key is removed: enter the key of the imported service.

An exported settings file never contains the stored key of an agent. After you import one in another browser, enter the key of each cloud agent there. Until then the agent cannot answer, and the AI panel says so.

## Using an answer in the web edition

In **Chat** and in **Actions**, the SQL in an answer has its own **Copy** and **Insert at caret**. Insert puts only that SQL into your script, on lines of its own. Ctrl+Z takes it out again. When an answer mixes SQL and text so that it is not clear where the SQL starts or ends, it is shown as the service wrote it, with **Copy** only.

**Stop** or Esc ends a running answer. The conversation stays. Text that has already arrived stays too, marked as incomplete. Leaving **Chat**, for **Actions** or for another page, also stops the answer. If nothing had arrived yet, your question is back in the box when you return.

If nothing arrives for a minute, the panel says so and goes on waiting. A slow model may still answer.

When an answer in **Chat** fails, **Retry** asks the question again. If you have changed the question in the box, it sends your new text. If you stop the new answer before its first word, the earlier one comes back.

## Schema-aware prompting

When AKML SQL talks to the AI, it includes the relevant table and column names from your database schema, so generated SQL references real objects instead of guessed ones.

## Stay in control

- Generated SQL is shown in a preview before it is inserted.
- Fixes and optimizations appear as diffs you accept or reject.
- No AI-generated statement is ever executed automatically.

If the AI suggests an object that does not exist in your schema, AKML SQL flags it instead of applying it silently.

Related: [IntelliSense](intellisense.md), [Static Code Analysis](static-analysis.md).
