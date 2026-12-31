import { useEffect, useRef, useState } from 'react'
import {
  addSharedFiles,
  listSharedFiles,
  removeSharedFile,
  sharedFileDownloadUrl,
} from '../api'
import { formatBytes, getFileExtension } from '../utils'
import { Icon } from './Icon'

export function FilesPanel({ isHost }) {
  const inputRef = useRef(null)
  const [files, setFiles] = useState([])
  const [status, setStatus] = useState('loading')
  const [isAdding, setIsAdding] = useState(false)
  const [actionError, setActionError] = useState('')

  async function refresh() {
    setStatus('loading')
    try {
      const next = await listSharedFiles()
      setFiles(next)
      setStatus('ready')
    } catch {
      setStatus('error')
    }
  }

  useEffect(() => {
    let active = true
    listSharedFiles()
      .then((next) => {
        if (!active) return
        setFiles(next)
        setStatus('ready')
      })
      .catch(() => {
        if (active) setStatus('error')
      })
    return () => {
      active = false
    }
  }, [])

  async function handleAdd(event) {
    const input = event.target
    const selected = Array.from(input.files ?? [])
    input.value = ''
    if (selected.length === 0) return
    setIsAdding(true)
    setActionError('')
    try {
      const added = await addSharedFiles(selected)
      setFiles((current) => [...current, ...added])
    } catch {
      setActionError("Couldn't add those files. Check the host and try again.")
    } finally {
      setIsAdding(false)
    }
  }

  async function handleRemove(id) {
    setActionError('')
    try {
      await removeSharedFile(id)
      setFiles((current) => current.filter((item) => item.id !== id))
    } catch {
      setActionError("Couldn't remove that file. Try again.")
    }
  }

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
          <button type="button" className="primary-button" onClick={refresh}>
            <Icon name="refresh" size={15} />
            <span>Try again</span>
          </button>
        </div>
      )}

      {status === 'ready' && hasFiles && (
        <ul className="file-list" aria-label="Shared files">
          {files.map((file) => (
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
                    onClick={() => handleRemove(file.id)}
                  >
                    <Icon name="close" size={15} />
                  </button>
                )}
              </div>
            </li>
          ))}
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
