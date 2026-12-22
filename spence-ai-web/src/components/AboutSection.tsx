import { useMutation, useQuery } from '@tanstack/react-query';
import { ArrowUpRight, Download, FolderOpen, RefreshCw } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { api, type UpdateStatus } from '../lib/api';
import { keys } from '../lib/hooks';
import { Button, ErrorNote, SectionTitle } from './ui';

const RELEASES = 'https://github.com/bilal-py/spence-ai/releases';

function isBusy(state: UpdateStatus['state'] | undefined) {
  return state === 'downloading' || state === 'verifying' || state === 'extracting' || state === 'restarting';
}

/** Version, one-click update notice and where the data lives. The update check runs in the desktop app only. */
export function AboutSection() {
  const info = useQuery({ queryKey: keys.app, queryFn: api.app.info, staleTime: 5 * 60_000 });
  const openFolder = useMutation({ mutationFn: api.app.openDataFolder });
  const data = info.data;

  const [updateStatus, setUpdateStatus] = useState<UpdateStatus | null>(null);
  const [startError, setStartError] = useState<string | null>(null);
  const sawOffline = useRef(false);

  const startUpdate = useMutation({
    mutationFn: api.app.startUpdate,
    onMutate: () => setStartError(null),
    onSuccess: (s) => setUpdateStatus(s),
    onError: (e) => setStartError(e instanceof Error ? e.message : 'Could not start the update.'),
  });

  // Check current installer status once (e.g. if started from the Windows tray).
  useEffect(() => {
    if (!data?.desktop) return;
    let active = true;
    api.app
      .updateStatus()
      .then((s) => {
        if (active && s.state !== 'idle') setUpdateStatus(s);
      })
      .catch(() => {});
    return () => {
      active = false;
    };
  }, [data?.desktop]);

  // Poll progress while downloading/verifying/extracting.
  useEffect(() => {
    if (!updateStatus || (updateStatus.state !== 'downloading' && updateStatus.state !== 'verifying' && updateStatus.state !== 'extracting')) {
      return;
    }
    const timer = window.setInterval(async () => {
      try {
        const next = await api.app.updateStatus();
        setUpdateStatus(next);
      } catch {
        // If the backend stopped unexpectedly, treat as restarting so we probe for recovery.
        setUpdateStatus((prev) => (prev ? { ...prev, state: 'restarting', message: 'Restarting Spence…' } : prev));
      }
    }, 500);
    return () => window.clearInterval(timer);
  }, [updateStatus?.state]);

  // Once restarting, wait for the old instance to exit and the new one to answer, then reload.
  useEffect(() => {
    if (updateStatus?.state !== 'restarting' || !data) return;
    sawOffline.current = false;
    const oldVersion = data.version;
    const timer = window.setInterval(async () => {
      try {
        const next = await api.app.info();
        if (next.version !== oldVersion || sawOffline.current) {
          window.location.reload();
        }
      } catch {
        sawOffline.current = true;
      }
    }, 1000);
    return () => window.clearInterval(timer);
  }, [updateStatus?.state, data]);

  if (!data) return <ErrorNote error={info.error} />;

  const busy = isBusy(updateStatus?.state);
  const canAutoUpdate = data.desktop && Boolean(data.updateAssetName);
  const percent = updateStatus?.percent ?? 0;

  return (
    <section className="max-w-3xl">
      <SectionTitle aside={<span className="num">Version {data.version}</span>}>About Spence</SectionTitle>

      {data.latestVersion && data.updateUrl && (
        <div className="mb-4 rounded-lg border border-pine/40 bg-pine-soft px-4 py-3">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="min-w-0">
              <p>
                <b>Spence {data.latestVersion} is out.</b>{' '}
                <span className="text-ink-soft">
                  {canAutoUpdate
                    ? 'Update right here and Spence will restart automatically. Your data stays as it is.'
                    : data.updateAssetName
                      ? `Download ${data.updateAssetName}, quit Spence, and replace this folder. Your data stays as it is.`
                      : 'Download it and replace this folder. Your data stays as it is.'}
                </span>
              </p>
              <div className="mt-1 flex flex-wrap items-center gap-x-4 gap-y-1 text-xs">
                {data.releaseNotesUrl && (
                  <a
                    href={data.releaseNotesUrl}
                    target="_blank"
                    rel="noreferrer"
                    className="inline-flex items-center gap-1 font-medium text-pine underline-offset-2 hover:underline"
                  >
                    What changed <ArrowUpRight className="size-3.5" aria-hidden />
                  </a>
                )}
                {canAutoUpdate && (
                  <a
                    href={data.updateUrl}
                    target="_blank"
                    rel="noreferrer"
                    className="inline-flex items-center gap-1 text-ink-soft underline-offset-2 hover:text-ink hover:underline"
                  >
                    <Download className="size-3.5" aria-hidden /> Download manually
                  </a>
                )}
              </div>
            </div>

            {canAutoUpdate ? (
              <Button
                type="button"
                variant="primary"
                busy={startUpdate.isPending || busy}
                onClick={() => startUpdate.mutate()}
                className="shrink-0"
              >
                <RefreshCw className="size-4" aria-hidden />{' '}
                {busy ? 'Updating…' : updateStatus?.state === 'failed' ? 'Try again' : 'Update now'}
              </Button>
            ) : (
              <a
                href={data.updateUrl}
                target="_blank"
                rel="noreferrer"
                className="inline-flex h-9 shrink-0 items-center gap-1.5 rounded-md bg-pine px-3.5 font-medium text-on-pine hover:bg-pine-strong"
              >
                <Download className="size-4" aria-hidden /> {data.updateAssetName ? 'Download update' : 'Get the update'}
              </a>
            )}
          </div>

          {busy && updateStatus && (
            <div className="mt-3">
              <div className="h-2 w-full overflow-hidden rounded-full bg-surface/80">
                <div
                  className="h-full bg-pine transition-[width] duration-200"
                  style={{ width: `${Math.max(4, percent)}%` }}
                />
              </div>
              <p className="mt-1.5 text-xs text-ink-soft">{updateStatus.message ?? 'Updating Spence…'}</p>
            </div>
          )}

          {(startError || updateStatus?.error) && (
            <p className="mt-3 text-sm text-brick">{startError ?? updateStatus?.error}</p>
          )}
        </div>
      )}

      <p className="text-ink-soft">
        Your data is in <code className="break-all rounded bg-sunken px-1.5 py-0.5 text-[0.85em] text-ink">{data.dataDirectory}</code>, along with
        backups and logs.
      </p>
      <div className="mt-3 flex flex-wrap items-center gap-x-4 gap-y-2">
        {data.desktop && (
          <button
            type="button"
            onClick={() => openFolder.mutate()}
            className="inline-flex h-9 items-center gap-1.5 rounded-md border border-line bg-surface px-3.5 font-medium hover:border-ink-faint"
          >
            <FolderOpen className="size-4" aria-hidden /> Open data folder
          </button>
        )}
        <a href={data.releaseNotesUrl ?? RELEASES} target="_blank" rel="noreferrer" className="text-sm text-ink-soft underline-offset-2 hover:text-ink hover:underline">
          Release notes
        </a>
        <a href="https://github.com/bilal-py/spence-ai" target="_blank" rel="noreferrer" className="text-sm text-ink-soft underline-offset-2 hover:text-ink hover:underline">
          Source code
        </a>
      </div>
      {data.desktop && !data.latestVersion && <p className="mt-3 text-xs text-ink-faint">Spence checks GitHub for a new version once a day. Nothing about you is sent.</p>}
      <ErrorNote error={openFolder.error} className="mt-3" />
    </section>
  );
}
