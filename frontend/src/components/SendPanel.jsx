import { useRef, useState } from 'react'
import { uploadFile } from '../api'
import { createId, formatBytes, getFileExtension } from '../utils'
import { Icon } from './Icon'

export function SendPanel() {
  const inputRef = useRef(null)
  const dragDepth = useRef(0)
  const [isDragging, setIsDragging] = useState(false)
  const [uploads, setUploads] = useState([])

  function patchUpload(id, patch) {
    setUploads((current) =>
      current.map((item) => (item.id === id ? { ...item, ...patch } : item)),
    )
  }

  async function startUpload(item) {
    patchUpload(item.id, { status: 'uploading', progress: 0 })
    try {
      await uploadFile(item.file, (progress) =>
        patchUpload(item.id, { progress }),
      )
      patchUpload(item.id, { status: 'done', progress: 100 })
    } catch {
      patchUpload(item.id, { status: 'failed' })
    }
  }

  function addFiles(fileList) {
    const files = Array.from(fileList ?? [])
    if (files.length === 0) return
    const items = files.map((file) => ({
      id: createId(),
      name: file.name,
      size: file.size,
      file,
      progress: 0,
      status: 'uploading',
    }))
    setUploads((current) => [...items, ...current])
    items.forEach((item) => {
      startUpload(item)
    })
  }

  function handleInputChange(event) {
    addFiles(event.target.files)
    event.target.value = ''
  }

  function handleDragEnter(event) {
    event.preventDefault()
    dragDepth.current += 1
    setIsDragging(true)
  }

  function handleDragOver(event) {
    event.preventDefault()
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
  }

  function handleDragLeave(event) {
    event.preventDefault()
    dragDepth.current = Math.max(0, dragDepth.current - 1)
    if (dragDepth.current === 0) setIsDragging(false)
  }

  function handleDrop(event) {
    event.preventDefault()
    dragDepth.current = 0
    setIsDragging(false)
    addFiles(event.dataTransfer.files)
  }

  function handleDropzoneKeyDown(event) {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault()
      inputRef.current?.click()
    }
  }

  function dismiss(id) {
    setUploads((current) => current.filter((item) => item.id !== id))
  }

  return (
    <section className="panel send-panel" aria-labelledby="send-title">
      <header className="panel-head">
        <div className="panel-heading">
          <h2 id="send-title" className="panel-title">
            Send to this PC
          </h2>
          <p className="panel-note">
            Pick files from this device and they land on the PC, ready to use.
          </p>
        </div>
      </header>

      <div
        className={`dropzone${isDragging ? ' is-dragging' : ''}`}
        role="button"
        tabIndex={0}
        aria-label="Choose files to send to this PC"
        onClick={() => inputRef.current?.click()}
        onKeyDown={handleDropzoneKeyDown}
        onDragEnter={handleDragEnter}
        onDragOver={handleDragOver}
        onDragLeave={handleDragLeave}
        onDrop={handleDrop}
      >
        <span className="dropzone-icon">
          <Icon name="upload" size={25} />
        </span>
        <span className="dropzone-title">Drop files here</span>
        <span className="dropzone-hint">
          or <span className="dropzone-link">browse your device</span>
        </span>
      </div>

      <input
        ref={inputRef}
        type="file"
        multiple
        className="visually-hidden"
        tabIndex={-1}
        aria-hidden="true"
        onChange={handleInputChange}
      />

      {uploads.length > 0 && (
        <ul className="transfer-list" aria-label="Uploads">
          {uploads.map((item) => (
            <li key={item.id} className={`transfer-item is-${item.status}`}>
              <span className="file-badge" aria-hidden="true">
                {getFileExtension(item.name)}
              </span>
              <div className="transfer-body">
                <div className="transfer-top">
                  <span className="transfer-name" title={item.name}>
                    {item.name}
                  </span>
                  <span className="transfer-size">
                    {formatBytes(item.size)}
                  </span>
                </div>
                {item.status === 'uploading' && (
                  <div className="progress-row">
                    <div
                      className="progress-track"
                      role="progressbar"
                      aria-valuemin="0"
                      aria-valuemax="100"
                      aria-valuenow={item.progress}
                      aria-label={`Uploading ${item.name}`}
                    >
                      <span
                        className="progress-fill"
                        style={{ width: `${item.progress}%` }}
                      />
                    </div>
                    <span className="progress-value">{item.progress}%</span>
                  </div>
                )}
                {item.status === 'done' && (
                  <span className="transfer-status is-done">
                    <Icon name="check" size={14} />
                    Saved to this PC
                  </span>
                )}
                {item.status === 'failed' && (
                  <span className="transfer-status is-failed">
                    Couldn&apos;t send.
                    <button
                      type="button"
                      className="text-button"
                      onClick={() => startUpload(item)}
                    >
                      Try again
                    </button>
                  </span>
                )}
              </div>
              {item.status !== 'uploading' && (
                <button
                  type="button"
                  className="icon-button"
                  aria-label={`Dismiss ${item.name}`}
                  onClick={() => dismiss(item.id)}
                >
                  <Icon name="close" size={15} />
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
