import { useCallback, useEffect, useRef, useState } from 'react'
import {
  DEFAULT_MAX_UPLOAD_BYTES,
  FILES_EVENTS_URL,
  addSharedFile,
  listSharedFiles,
  removeSharedFile,
  sharedFileDownloadUrl,
} from '../api'
import { formatBytes, getFileExtension } from '../utils'
import { Icon } from './Icon'

export function FilesPanel({
  isHost,
  maxUploadBytes = DEFAULT_MAX_UPLOAD_BYTES,
  onUnauthorized,
}) {
  const inputRef = useRef(null)
  const addAbortRef = useRef(null)
  const [files, setFiles] = useState([])
  const [status, setStatus] = useState('loading')
  const [addState, setAddState] = useState(null)
  const [removingIds, setRemovingIds] = useState(() => new Set())
  const [actionError, setActionError] = useState('')

  const syncFiles = useCallback(
    async ({ showSpinner = false } = {}) => {
      if (showSpinner) {
        setStatus('loading')
        setActionError('')
      }
      try {
        const next = await listSharedFiles()
        setFiles(next)
        setStatus('ready')
      } catch (err) {
        if (err?.status === 401) {
          onUnauthorized?.()
          return
        }
        if (showSpinner) {
          setStatus('error')
        }
      }
    },
    [onUnauthorized],
  )

  useEffect(() => {
    let active = true
    listSharedFiles()
      .then((next) => {
        if (!active) return
        setFiles(next)
        setStatus('ready')
      })
      .catch((err) => {
        if (!active) return
        if (err?.status === 401) {
          onUnauthorized?.()
          return
        }
        setStatus('error')
      })
    return () => {
      active = false
    }
  }, [onUnauthorized])

  useEffect(() => {
    const source = new EventSource(FILES_EVENTS_URL)
    const handleChanged = () => {
      syncFiles({ showSpinner: false })
    }
    const handleRevoked = () => {
      source.close()
      onUnauthorized?.('This device was disconnected by the PC.')
    }
    source.addEventListener('files-changed', handleChanged)
    source.addEventListener('revoked', handleRevoked)

    const handleVisibility = () => {
      if (document.visibilityState === 'visible') {
        syncFiles({ showSpinner: false })
      }
    }
    const handleFocus = () => {
      syncFiles({ showSpinner: false })
    }

    document.addEventListener('visibilitychange', handleVisibility)
    window.addEventListener('focus', handleFocus)

    return () => {
      source.removeEventListener('files-changed', handleChanged)
      source.removeEventListener('revoked', handleRevoked)
      source.close()
      document.removeEventListener('visibilitychange', handleVisibility)
      window.removeEventListener('focus', handleFocus)
    }
  }, [onUnauthorized, syncFiles])

  useEffect(() => {
    return () => {
      addAbortRef.current?.abort()
    }
  }, [])

  async function handleAdd(event) {
    const input = event.target
    const selected = Array.from(input.files ?? [])
    input.value = ''
    if (selected.length === 0) return

    const controller = new AbortController()
    addAbortRef.current = controller
    setActionError('')

    const errors = []
    for (let index = 0; index < selected.length; index += 1) {
      if (controller.signal.aborted) break

      const file = selected[index]
      if (file.size > maxUploadBytes) {
        errors.push(`${file.name} exceeds ${formatBytes(maxUploadBytes)}.`)
        continue
      }

      setAddState({
        name: file.name,
        index: index + 1,
        total: selected.length,
        progress: 0,
      })

      try {
        await addSharedFile(
          file,
          (progress) =>
            setAddState((current) =>
              current ? { ...current, progress } : current,
            ),
          { signal: controller.signal },
        )
      } catch (err) {
        if (err?.name === 'AbortError') break
        if (err?.status === 401) {
          onUnauthorized?.()
          break
        }
        errors.push(err?.message || `Couldn't add ${file.name}.`)
      }
    }

    addAbortRef.current = null
    setAddState(null)
    if (errors.length > 0) {
      setActionError(errors[0])
    }
    await syncFiles({ showSpinner: false })
  }

  function cancelAdd() {
    addAbortRef.current?.abort()
  }

  async function handleRemove(id) {
    if (removingIds.has(id)) return
    setActionError('')
    setRemovingIds((current) => {
      const next = new Set(current)
      next.add(id)
      return next
    })

    try {
      await removeSharedFile(id)
      setFiles((current) => current.filter((item) => item.id !== id))
    } catch (err) {
      if (err?.status === 404) {
        setFiles((current) => current.filter((item) => item.id !== id))
        await syncFiles({ showSpinner: false })
      } else if (err?.status === 401) {
        onUnauthorized?.()
      } else {
        setActionError(err?.message || "Couldn't remove that file. Try again.")
      }
    } finally {
      setRemovingIds((current) => {
        const next = new Set(current)
        next.delete(id)
        return next
      })
    }
  }

  const isAdding = addState !== null
  const totalBytes = files.reduce((sum, item) => sum + item.size, 0)
  const hasFiles = files.length > 0

  return (
    <section className="panel files-panel" aria-labelledby="files-title">
      <header className="panel-head">
        <div className="panel-heading">
          <h2 id="files-title" className="panel-title">
            Take from this PC
          </h2>
          <p className="panel-note">
            {hasFiles
              ? `${files.length} ${files.length === 1 ? 'file' : 'files'}, ${formatBytes(totalBytes)} ready to download.`
              : 'Files shared on the PC show up here to grab on your phone.'}
          </p>
        </div>
        {isHost && status === 'ready' && hasFiles && (
          <button
            type="button"
            className="primary-button"
            onClick={() => inputRef.current?.click()}
            disabled={isAdding}
          >
            <Icon name="plus" size={16} />
            <span>{isAdding ? 'Adding…' : 'Add files'}</span>
          </button>
        )}
      </header>

      <input
        ref={inputRef}
        type="file"
        multiple
        className="visually-hidden"
        tabIndex={-1}
        aria-hidden="true"
        onChange={handleAdd}
      />

      {addState && (
        <div className="add-progress" aria-live="polite">
          <div className="transfer-top">
            <span className="transfer-name" title={addState.name}>
              Adding {addState.name}
              {addState.total > 1
                ? ` (${addState.index}/${addState.total})`
                : ''}
            </span>
            <button
              type="button"
              className="text-button"
              onClick={cancelAdd}
            >
              Cancel
            </button>
          </div>
          <div className="progress-row">
            <div
              className="progress-track"
              role="progressbar"
              aria-valuemin="0"
              aria-valuemax="100"
              aria-valuenow={addState.progress}
              aria-label={`Adding ${addState.name}`}
            >
              <span
                className="progress-fill"
                style={{ width: `${addState.progress}%` }}
              />
            </div>
            <span className="progress-value">{addState.progress}%</span>
          </div>
        </div>
      )}

      {actionError && (
        <p className="panel-error" role="alert">
          {actionError}
        </p>
      )}

      {status === 'loading' && (
        <div className="files-empty" aria-busy="true">
          <span className="spinner" aria-hidden="true" />
          <p className="files-empty-note">Loading shared files…</p>
        </div>
      )}

      {status === 'error' && (
        <div className="files-empty">
          <span className="files-empty-icon is-error">
            <Icon name="alert" size={26} />
          </span>
          <p className="files-empty-title">Couldn&apos;t load files</p>
          <p className="files-empty-note">
            The host didn&apos;t answer. Check that the backend is running.
          </p>
          <button
            type="button"
            className="primary-button"
            onClick={() => syncFiles({ showSpinner: true })}
          >
            <Icon name="refresh" size={15} />
            <span>Try again</span>
          </button>
        </div>
      )}

      {status === 'ready' && hasFiles && (
        <ul className="file-list" aria-label="Shared files">
          {files.map((file) => {
            const isRemoving = removingIds.has(file.id)
            return (
              <li key={file.id} className="file-row">
                <span className="file-badge" aria-hidden="true">
                  {getFileExtension(file.name)}
                </span>
                <div className="file-body">
                  <span className="file-name" title={file.name}>
                    {file.name}
                  </span>
                  <span className="file-meta">{formatBytes(file.size)}</span>
                </div>
                <div className="file-actions">
                  <a
                    className="download-button"
                    href={sharedFileDownloadUrl(file.id)}
                    download={file.name}
                    aria-label={`Download ${file.name}`}
                  >
                    <Icon name="download" size={16} />
                    <span>Download</span>
                  </a>
                  {isHost && (
                    <button
                      type="button"
                      className="icon-button"
                      aria-label={`Remove ${file.name} from shared files`}
                      disabled={isRemoving}
                      onClick={() => handleRemove(file.id)}
                    >
                      <Icon name="close" size={15} />
                    </button>
                  )}
                </div>
              </li>
            )
          })}
        </ul>
      )}

      {status === 'ready' && !hasFiles && (
        <div className="files-empty">
          <span className="files-empty-icon">
            <Icon name="box" size={28} />
          </span>
          <p className="files-empty-title">Nothing shared yet</p>
          <p className="files-empty-note">
            {isHost
              ? 'Add a few files from this PC and they will be ready to grab on your phone.'
              : 'Files added on the PC will appear here to download.'}
          </p>
          {isHost && (
            <button
              type="button"
              className="primary-button"
              onClick={() => inputRef.current?.click()}
              disabled={isAdding}
            >
              <Icon name="plus" size={16} />
              <span>{isAdding ? 'Adding…' : 'Add files'}</span>
            </button>
          )}
        </div>
      )}
    </section>
  )
}
