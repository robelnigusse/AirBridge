import { useCallback, useEffect, useRef, useState } from 'react'
import { DEFAULT_MAX_UPLOAD_BYTES, uploadFile } from '../api'
import { createId, formatBytes, getFileExtension } from '../utils'
import { Icon } from './Icon'

const MAX_CONCURRENT_UPLOADS = 3
const IS_ANDROID = /android/i.test(navigator.userAgent ?? '')

function hasFileTransfer(event) {
  const types = event.dataTransfer?.types
  if (!types) return false
  return Array.from(types).includes('Files')
}

export function SendPanel({
  maxUploadBytes = DEFAULT_MAX_UPLOAD_BYTES,
  onUnauthorized,
}) {
  const allInputRef = useRef(null)
  const filesInputRef = useRef(null)
  const mediaInputRef = useRef(null)
  const dragDepth = useRef(0)
  const controllersRef = useRef(new Map())
  const queueRef = useRef([])
  const activeCountRef = useRef(0)
  const [isDragging, setIsDragging] = useState(false)
  const [uploads, setUploads] = useState([])

  useEffect(() => {
    function resetDrag() {
      dragDepth.current = 0
      setIsDragging(false)
    }
    window.addEventListener('dragend', resetDrag)
    window.addEventListener('drop', resetDrag)
    window.addEventListener('blur', resetDrag)
    return () => {
      window.removeEventListener('dragend', resetDrag)
      window.removeEventListener('drop', resetDrag)
      window.removeEventListener('blur', resetDrag)
    }
  }, [])

  useEffect(() => {
    const controllers = controllersRef.current
    return () => {
      controllers.forEach((controller) => controller.abort())
      controllers.clear()
      queueRef.current = []
    }
  }, [])

  const patchUpload = useCallback((id, patch) => {
    setUploads((current) =>
      current.map((item) => (item.id === id ? { ...item, ...patch } : item)),
    )
  }, [])

  const runNext = useCallback(function processQueue() {
    while (
      activeCountRef.current < MAX_CONCURRENT_UPLOADS &&
      queueRef.current.length > 0
    ) {
      const next = queueRef.current.shift()
      if (!next) continue

      activeCountRef.current += 1
      const controller = new AbortController()
      controllersRef.current.set(next.id, controller)
      patchUpload(next.id, { status: 'uploading', progress: 0, error: '' })

      uploadFile(
        next.file,
        (progress) => patchUpload(next.id, { progress }),
        { signal: controller.signal },
      )
        .then(() => {
          patchUpload(next.id, { status: 'done', progress: 100, error: '' })
        })
        .catch((err) => {
          if (err?.name === 'AbortError') {
            patchUpload(next.id, { status: 'cancelled', error: '' })
          } else {
            if (err?.status === 401) {
              onUnauthorized?.()
            }
            patchUpload(next.id, {
              status: 'failed',
              error: err?.message || "Couldn't send.",
            })
          }
        })
        .finally(() => {
          controllersRef.current.delete(next.id)
          activeCountRef.current = Math.max(0, activeCountRef.current - 1)
          processQueue()
        })
    }
  }, [onUnauthorized, patchUpload])

  function enqueueItem(item) {
    queueRef.current.push(item)
    runNext()
  }

  function addFiles(fileList) {
    const files = Array.from(fileList ?? [])
    if (files.length === 0) return

    const newItems = []
    const toQueue = []

    for (const file of files) {
      const tooLarge = file.size > maxUploadBytes
      const item = {
        id: createId(),
        name: file.name,
        size: file.size,
        file,
        progress: 0,
        status: tooLarge ? 'failed' : 'queued',
        error: tooLarge
          ? `Too large (max ${formatBytes(maxUploadBytes)}).`
          : '',
      }
      newItems.push(item)
      if (!tooLarge) {
        toQueue.push(item)
      }
    }

    setUploads((current) => [...newItems, ...current])
    toQueue.forEach(enqueueItem)
  }

  function retryUpload(item) {
    if (item.size > maxUploadBytes) return
    patchUpload(item.id, { status: 'queued', progress: 0, error: '' })
    enqueueItem(item)
  }

  function cancelUpload(id) {
    const queueIndex = queueRef.current.findIndex((item) => item.id === id)
    if (queueIndex >= 0) {
      queueRef.current.splice(queueIndex, 1)
      patchUpload(id, { status: 'cancelled', error: '' })
      return
    }

    const controller = controllersRef.current.get(id)
    if (controller) {
      controller.abort()
    }
  }

  function handleInputChange(event) {
    addFiles(event.target.files)
    event.target.value = ''
  }

  function handleDragEnter(event) {
    if (!hasFileTransfer(event)) return
    event.preventDefault()
    dragDepth.current += 1
    setIsDragging(true)
  }

  function handleDragOver(event) {
    if (!hasFileTransfer(event)) return
    event.preventDefault()
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
  }

  function handleDragLeave(event) {
    if (!hasFileTransfer(event)) return
    event.preventDefault()
    dragDepth.current = Math.max(0, dragDepth.current - 1)
    if (dragDepth.current === 0) setIsDragging(false)
  }

  function handleDrop(event) {
    if (!hasFileTransfer(event)) return
    event.preventDefault()
    dragDepth.current = 0
    setIsDragging(false)
    addFiles(event.dataTransfer.files)
  }

  function handleDropzoneKeyDown(event) {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault()
      allInputRef.current?.click()
    }
  }

  function dismiss(id) {
    setUploads((current) => current.filter((item) => item.id !== id))
  }

  function clearFinished() {
    setUploads((current) =>
      current.filter(
        (item) => item.status === 'queued' || item.status === 'uploading',
      ),
    )
  }

  const hasFinished = uploads.some(
    (item) => item.status !== 'queued' && item.status !== 'uploading',
  )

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
        {hasFinished && (
          <button
            type="button"
            className="text-button clear-button"
            onClick={clearFinished}
          >
            Clear finished
          </button>
        )}
      </header>

      <div
        className={`dropzone${isDragging ? ' is-dragging' : ''}`}
        role="button"
        tabIndex={0}
        aria-label="Choose files to send to this PC"
        onClick={() => allInputRef.current?.click()}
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

      <div className="picker-actions">
        <button
          type="button"
          className="picker-button"
          onClick={() => filesInputRef.current?.click()}
        >
          <Icon name="box" size={15} />
          <span>Browse files</span>
        </button>
        <button
          type="button"
          className="picker-button"
          onClick={() => mediaInputRef.current?.click()}
        >
          <Icon name="phone" size={15} />
          <span>Photos &amp; videos</span>
        </button>
      </div>

      <input
        ref={allInputRef}
        id="airbridge-upload-all"
        name="files"
        type="file"
        multiple
        accept={IS_ANDROID ? '*/*' : undefined}
        className="visually-hidden"
        tabIndex={-1}
        aria-hidden="true"
        onChange={handleInputChange}
      />

      <input
        ref={filesInputRef}
        id="airbridge-upload-files"
        name="files"
        type="file"
        multiple
        accept={IS_ANDROID ? 'application/octet-stream' : undefined}
        className="visually-hidden"
        tabIndex={-1}
        aria-hidden="true"
        onChange={handleInputChange}
      />

      <input
        ref={mediaInputRef}
        id="airbridge-upload-media"
        name="files"
        type="file"
        multiple
        accept="image/*,video/*"
        className="visually-hidden"
        tabIndex={-1}
        aria-hidden="true"
        onChange={handleInputChange}
      />

      {uploads.length > 0 && (
        <ul className="transfer-list" aria-label="Uploads">
          {uploads.map((item) => {
            const isActive =
              item.status === 'queued' || item.status === 'uploading'
            return (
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
                  {item.status === 'queued' && (
                    <span className="transfer-status is-queued">
                      Waiting to send…
                    </span>
                  )}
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
                  {item.status === 'cancelled' && (
                    <span className="transfer-status is-cancelled">
                      Cancelled.
                      <button
                        type="button"
                        className="text-button"
                        onClick={() => retryUpload(item)}
                      >
                        Send again
                      </button>
                    </span>
                  )}
                  {item.status === 'failed' && (
                    <span className="transfer-status is-failed">
                      <span>{item.error || "Couldn't send."}</span>
                      {item.size <= maxUploadBytes && (
                        <button
                          type="button"
                          className="text-button"
                          onClick={() => retryUpload(item)}
                        >
                          Try again
                        </button>
                      )}
                    </span>
                  )}
                </div>
                {isActive ? (
                  <button
                    type="button"
                    className="icon-button"
                    aria-label={`Cancel ${item.name}`}
                    title="Cancel"
                    onClick={() => cancelUpload(item.id)}
                  >
                    <Icon name="close" size={15} />
                  </button>
                ) : (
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
            )
          })}
        </ul>
      )}
    </section>
  )
}
