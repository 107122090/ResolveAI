# ResolveAI · Incident & Customer Support Copilot

ResolveAI helps a support agent triage incidents and draft a response grounded in a small knowledge base. The agent can edit, approve, reject, escalate, or resolve a ticket. **No customer messages are sent by this app.**

## Run on a Mac

1. Start Docker Desktop. Check that `docker compose version` works in Terminal.
2. Open Terminal in the project folder, then run:

   ```bash
   docker compose up --build
   ```

3. Open **http://localhost:4200**. Click **Use example → Create ticket → Analyze and draft**. The sample payment ticket should receive a billing classification and show KB-101 as its source.
4. Edit the draft and select **Approve reply**. Add an agent note to escalate or resolve it. Reload the page to check that ticket state and history persist.

The default demo uses hashed token vectors indexed by FAISS and fixed draft templates. It runs without a Gemini key or external model calls; it is not semantic retrieval or model-generated drafting. Use Control+C to stop the services; `docker compose down` removes containers and keeps your database volume.

### Enable Gemini RAG (optional)

```bash
cp .env.example .env
```

Put an API key in `.env` as `GEMINI_API_KEY`, then run `docker compose up --build` again. You can override the model IDs in that file. FastAPI embeds the knowledge base and ticket with Gemini, retrieves relevant records with FAISS, and passes them to Gemini using a LangChain prompt. It rejects source IDs not present in the retrieved results; an agent still checks whether the answer actually follows the source.

**Use fictional tickets.** Gemini mode sends the ticket text and knowledge content to Google's Gemini API and may incur charges. Never commit `.env` or add customer data. Only the web port is exposed, bound to loopback. There is no authentication or role-based access, so do not deploy this demo as-is.

## Architecture

```text
Angular agent UI → ASP.NET Core API → PostgreSQL (tickets, versions, history)
                         └→ FastAPI → LangChain prompt + FAISS → Gemini (optional)
```

- Angular: queue, new-ticket form, editable draft, citations, and activity history.
- ASP.NET Core: API validates workflow transitions. Optimistic version checks prevent stale reviews from overwriting newer changes.
- PostgreSQL: automatic table initialization and a persistent Docker volume.
- FastAPI: ticket classification, priority, source retrieval, and drafting. Sample knowledge records are in `ai/knowledge.json`.

### Smoke test

With the local stack running in demo mode:

```bash
python3 tests/smoke.py
```

This creates a synthetic ticket and checks draft retrieval, approval, escalation, resolution, and persisted history.

### Publish your copy to GitHub

From the extracted `ResolveAI` folder, use the GitHub CLI while signed into your account. Choose `--public` instead of `--private` only if you want anyone with the résumé link to see the code.

```bash
gh auth login
git init -b main
git add .
git status --short
git commit -m "Initial ResolveAI portfolio MVP"
gh repo create ResolveAI --private --source=. --remote=origin --push
gh repo view --web
```

Confirm that no `.env` or private file is staged before committing. If the repo name is already taken in your account, use a different name rather than overwriting an existing repository.
