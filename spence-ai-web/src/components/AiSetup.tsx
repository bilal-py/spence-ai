import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clsx } from 'clsx';
import { ArrowLeft, Check, Cloud, Cpu, ExternalLink } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { api, type PullProgress, type Settings } from '../lib/api';
import { celebrate } from '../lib/celebrate';
import { keys, useSettings } from '../lib/hooks';
import { Dialog } from './Dialog';
import { Button, ErrorNote } from './ui';

export const OLLAMA_DOWNLOAD = 'https://ollama.com/download';
export const GEMINI_KEYS = 'https://aistudio.google.com/apikey';
export const AI_GUIDE = 'https://bilal-py.github.io/spence-ai/ai-setup.html';
const GEMINI_MODEL = 'gemini-2.5-flash';

const gb = (bytes: number) => (bytes / 1024 ** 3).toFixed(1);

/** Ollama's own words ("pulling f535f83ec568", "verifying sha256 digest") in plain English. */
function pullStep(status: string | undefined) {
  if (!status || status === 'pulling manifest') return 'Starting';
  if (status.startsWith('pulling')) return 'Downloading';
  if (status.startsWith('verifying')) return 'Checking the download';
  return 'Finishing';
}

/** A model arrives in parts: one big file and a few tiny ones. Only the big one is worth a progress bar. */
const BIG_PART = 50 * 1024 ** 2;

/**
 * Ollama without the terminal: says whether it's running (and checks again every few seconds until it is), suggests a
 * model for this computer's memory, and downloads it with a progress bar. Calls onReady with a model that's installed.
 */
export function LocalAiHelper({ url, selected, onReady }: { url: string; selected?: string; onReady: (model: string) => void }) {
  const qc = useQueryClient();
  const status = useQuery({
    queryKey: ['local-ai', url],
    queryFn: () => api.localAi.status(url),
    refetchInterval: (q) => (q.state.data?.ollamaRunning ? false : 3000),
    retry: false,
  });
  const [progress, setProgress] = useState<{ model: string; p: PullProgress | null } | null>(null);
  const abort = useRef<AbortController | null>(null);
  useEffect(() => () => abort.current?.abort(), []);

  const pull = useMutation({
    mutationFn: async (model: string) => {
      abort.current = new AbortController();
      setProgress({ model, p: null });
      await api.localAi.pull(url, model, (p) => setProgress({ model, p: p.total && p.total >= BIG_PART ? p : { ...p, total: null, completed: null } }), abort.current.signal);
      return model;
    },
    onSuccess: (model) => {
      qc.invalidateQueries({ queryKey: ['local-ai', url] });
      qc.invalidateQueries({ queryKey: ['ollama-models', url] });
      onReady(model);
    },
    onSettled: () => setProgress(null),
  });

  const data = status.data;
  if (!data) return <p className="text-sm text-ink-soft">Looking for Ollama on this computer…</p>;

  if (!data.ollamaRunning) {
    return (
      <div className="rounded-lg border border-line bg-paper p-4">
        <p className="font-medium">Ollama isn’t running on this computer yet.</p>
        <ol className="mt-2 list-decimal space-y-1 pl-5 text-sm text-ink-soft">
          <li>Download Ollama and install it like any other app. It’s free.</li>
          <li>Open it once. It sits quietly in the tray or menu bar.</li>
          <li>Come back here. Spence notices by itself.</li>
        </ol>
        <div className="mt-3 flex flex-wrap items-center gap-3">
          <a href={OLLAMA_DOWNLOAD} target="_blank" rel="noreferrer" className="inline-flex h-9 items-center gap-1.5 rounded-md bg-pine px-3.5 font-medium text-on-pine hover:bg-pine-strong">
            Download Ollama <ExternalLink className="size-3.5" aria-hidden />
          </a>
          <span className="inline-flex items-center gap-2 text-xs text-ink-faint">
            <span className="size-2 animate-pulse rounded-full bg-ochre" aria-hidden /> Checking every few seconds
          </span>
        </div>
      </div>
    );
  }

  const installed = (name: string) => data.installed.some((m) => m === name || m === `${name}:latest`);
  const models = [data.recommended, ...data.models.filter((m) => m.name !== data.recommended.name)];
  const others = data.installed.filter((name) => !data.models.some((m) => name === m.name || name === `${m.name}:latest`));

  return (
    <div className="grid gap-3">
      <p className="inline-flex items-center gap-1.5 text-sm text-pine">
        <Check className="size-4" aria-hidden /> Ollama is running
        {data.ramGb > 0 && <span className="text-ink-faint">· this computer has {data.ramGb} GB of memory</span>}
      </p>
      {data.ramGb > 0 && data.ramGb < 8 && (
        <p className="text-sm text-ochre">That’s tight for a local model: it will be slow. A free Gemini key will work better on this computer.</p>
      )}
      {models.map((m) => {
        const busy = progress?.model === m.name;
        const have = installed(m.name);
        const pct = busy && progress.p?.total ? Math.round(((progress.p.completed ?? 0) / progress.p.total) * 100) : null;
        return (
          <div
            key={m.name}
            className={clsx('rounded-lg border p-4', selected === m.name ? 'border-pine shadow-[inset_0_0_0_1px_var(--pine)]' : 'border-line')}
          >
            <div className="flex flex-wrap items-start justify-between gap-3">
              <div className="min-w-0">
                <p className="font-medium">
                  {m.label} <code className="rounded bg-sunken px-1 text-sm">{m.name}</code>
                  {m.name === data.recommended.name && <span className="ml-2 rounded-full bg-pine-soft px-2 py-0.5 text-xs text-pine">Best fit here</span>}
                </p>
                <p className="mt-1 text-sm text-ink-soft">
                  {m.note} {m.downloadGb} GB download.
                </p>
              </div>
              {have ? (
                <Button type="button" size="sm" variant={selected === m.name ? 'ghost' : 'secondary'} onClick={() => onReady(m.name)} disabled={selected === m.name}>
                  {selected === m.name ? (
                    <>
                      <Check className="size-4" aria-hidden /> In use
                    </>
                  ) : (
                    'Use this'
                  )}
                </Button>
              ) : busy ? (
                <Button type="button" size="sm" variant="ghost" onClick={() => abort.current?.abort()}>
                  Cancel
                </Button>
              ) : (
                <Button type="button" size="sm" variant="primary" onClick={() => pull.mutate(m.name)} disabled={pull.isPending}>
                  Download
                </Button>
              )}
            </div>
            {busy && (
              <div className="mt-3">
                <div className="h-2 overflow-hidden rounded-full bg-sunken" role="progressbar" aria-valuenow={pct ?? undefined} aria-valuemin={0} aria-valuemax={100}>
                  <div className={clsx('h-full rounded-full bg-pine transition-[width]', pct === null && 'w-1/4 animate-pulse')} style={pct === null ? undefined : { width: `${pct}%` }} />
                </div>
                <p className="mt-1.5 text-xs text-ink-faint">
                  {progress.p?.total ? `${gb(progress.p.completed ?? 0)} of ${gb(progress.p.total)} GB · ${pct}%.` : `${pullStep(progress.p?.status)}…`}
                  {' '}You can keep using Spence, just leave this open.
                </p>
              </div>
            )}
          </div>
        );
      })}
      {others.length > 0 && (
        <p className="flex flex-wrap items-center gap-2 text-sm text-ink-soft">
          Also on this computer:
          {others.map((name) => (
            <button
              key={name}
              type="button"
              onClick={() => onReady(name)}
              className={clsx('rounded-md border px-2 py-0.5 font-mono text-xs', selected === name ? 'border-pine text-pine' : 'border-line hover:border-ink-faint')}
            >
              {name}
            </button>
          ))}
        </p>
      )}
      {pull.isError && !(pull.error instanceof DOMException) && <ErrorNote error={pull.error} />}
    </div>
  );
}

type Step = 'choose' | 'local' | 'gemini' | 'done';

/** First run: ask how Spence should get its AI, and set it up without anyone touching a terminal or a URL. */
export function AiSetupDialog() {
  const data = useSettings().data;
  // Decided once, from the first answer: saving inside the flow marks setup done, and the flow must stay open to say so.
  const [show, setShow] = useState<boolean | null>(null);
  if (data && show === null) setShow(!data.aiSetupDone);
  if (!data || !show) return null;
  return <AiSetupFlow saved={data} onClose={() => setShow(false)} />;
}

function AiSetupFlow({ saved, onClose }: { saved: Settings; onClose: () => void }) {
  const qc = useQueryClient();
  const [step, setStep] = useState<Step>('choose');
  const [chosen, setChosen] = useState('');

  const finish = useMutation({
    mutationFn: api.settings.aiSetupDone,
    onSuccess: (s) => qc.setQueryData(keys.settings, s),
  });

  // Closing at any point counts as "later": the choice is always in Settings.
  const close = () => {
    if (!saved.aiSetupDone) finish.mutate();
    onClose();
  };

  const useLocal = useMutation({
    mutationFn: (model: string) =>
      api.settings.update({ aiProvider: 'Ollama', aiModel: model, ollamaUrl: saved.ollamaUrl, apiKey: null, currency: saved.currency }),
    onSuccess: (s, model) => {
      setChosen(model);
      setStep('done');
      celebrate();
      qc.setQueryData(keys.settings, s);
    },
  });

  const title = step === 'done' ? 'You’re all set' : step === 'local' ? 'AI on this computer' : step === 'gemini' ? 'Google Gemini' : 'How should Spence read your statements?';

  return (
    <Dialog open onClose={close} title={title} wide>
      {step !== 'choose' && step !== 'done' && (
        <button type="button" onClick={() => setStep('choose')} className="-mt-3 mb-4 inline-flex items-center gap-1 text-sm text-ink-soft hover:text-ink">
          <ArrowLeft className="size-4" aria-hidden /> Back
        </button>
      )}

      {step === 'choose' && (
        <>
          <p className="text-ink-soft">
            Spence uses AI to read statements and receipts, sort spending into categories and answer questions. Both options are free. You can switch
            any time in Settings.
          </p>
          <div className="mt-5 grid gap-3 sm:grid-cols-2">
            <Choice icon={Cpu} title="On this computer" tag="Private" onClick={() => setStep('local')}>
              Runs with Ollama, a free app. Nothing leaves your computer. Needs about 3 GB of space and 8 GB of memory, and it’s slower.
            </Choice>
            <Choice icon={Cloud} title="Google Gemini" tag="Easiest" onClick={() => setStep('gemini')}>
              A free key from Google, ready in two minutes. Fast and the most accurate, on any computer. Statements are sent to Google.
            </Choice>
          </div>
          <div className="mt-5 flex flex-wrap items-center justify-between gap-3 text-sm">
            <a href={AI_GUIDE} target="_blank" rel="noreferrer" className="text-ink-soft underline-offset-2 hover:text-ink hover:underline">
              Help me choose
            </a>
            <button type="button" onClick={close} className="text-ink-soft underline-offset-2 hover:text-ink hover:underline">
              Decide later. You can still add expenses by hand.
            </button>
          </div>
        </>
      )}

      {step === 'local' && (
        <>
          <LocalAiHelper url={saved.ollamaUrl} onReady={(m) => useLocal.mutate(m)} />
          <ErrorNote error={useLocal.error} className="mt-3" />
        </>
      )}

      {step === 'gemini' && (
        <GeminiStep
          saved={saved}
          onSaved={(s) => {
            setChosen('Gemini');
            setStep('done');
            celebrate();
            qc.setQueryData(keys.settings, s);
          }}
        />
      )}

      {step === 'done' && (
        <>
          <p className="text-ink-soft">
            Spence will use <strong className="text-ink">{chosen}</strong>. Import a bank statement, a CSV or a receipt photo and check what it found
            before anything is saved.
          </p>
          <div className="mt-5 flex flex-wrap gap-3">
            <Link to="/import" onClick={onClose} className="inline-flex h-9 items-center rounded-md bg-pine px-3.5 font-medium text-on-pine hover:bg-pine-strong">
              Import a statement
            </Link>
            <Button type="button" onClick={onClose}>
              Close
            </Button>
          </div>
        </>
      )}
    </Dialog>
  );
}

function GeminiStep({ saved, onSaved }: { saved: Settings; onSaved: (s: Settings) => void }) {
  const [key, setKey] = useState('');
  const input = { aiProvider: 'Gemini' as const, aiModel: GEMINI_MODEL, ollamaUrl: saved.ollamaUrl, apiKey: key.trim(), currency: saved.currency };
  const save = useMutation({
    mutationFn: async () => {
      await api.settings.test(input);
      return api.settings.update(input);
    },
    onSuccess: onSaved,
  });

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      <ol className="list-decimal space-y-2 pl-5 text-ink-soft">
        <li>
          Open{' '}
          <a href={GEMINI_KEYS} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 font-medium text-pine underline-offset-2 hover:underline">
            Google AI Studio <ExternalLink className="size-3.5" aria-hidden />
          </a>{' '}
          and sign in with your Google account.
        </li>
        <li>
          Click <strong className="text-ink">Create API key</strong> and copy it.
        </li>
        <li>Paste it here.</li>
      </ol>
      <label className="label mt-5" htmlFor="setup-key">
        Gemini API key
      </label>
      <input id="setup-key" className="field" type="password" autoComplete="off" placeholder="AIza…" value={key} onChange={(e) => setKey(e.target.value)} required />
      <p className="mt-2 text-xs text-ink-faint">
        It’s stored encrypted on this computer and only ever sent to Google. The free tier is plenty for one person; Google may use free-tier
        requests to improve its models.
      </p>
      <div className="mt-5 flex items-center gap-3">
        <Button type="submit" variant="primary" busy={save.isPending} disabled={!key.trim()}>
          Check and save
        </Button>
        {save.isPending && <span className="text-sm text-ink-faint">Asking Gemini…</span>}
      </div>
      <ErrorNote error={save.error} className="mt-3" />
    </form>
  );
}

function Choice({ icon: Icon, title, tag, onClick, children }: { icon: typeof Cpu; title: string; tag: string; onClick: () => void; children: ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className="flex flex-col items-start gap-1.5 rounded-lg border border-line bg-surface p-4 text-left transition-colors hover:border-pine hover:bg-pine-soft/30"
    >
      <span className="flex w-full items-center justify-between">
        <Icon className="size-5 text-ink-soft" strokeWidth={1.75} aria-hidden />
        <span className="rounded-full bg-sunken px-2 py-0.5 text-xs text-ink-soft">{tag}</span>
      </span>
      <span className="font-display text-lg font-semibold">{title}</span>
      <span className="text-sm text-ink-soft">{children}</span>
    </button>
  );
}
