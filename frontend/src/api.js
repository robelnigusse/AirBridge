export const QR_IMAGE_URL = '/api/connection/qr'
export const FILES_EVENTS_URL = '/api/files/events'
export const DEFAULT_MAX_UPLOAD_BYTES = 2 * 1024 * 1024 * 1024

const CLIENT_HEADER = { 'X-AirBridge-Request': '1' }

export class ApiError extends Error {
  constructor(message, status = 0) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

function defaultMessageForStatus(status, fallback) {
  switch (status) {
    case 401:
      return 'Pairing required. Enter the code shown on the PC.'
    case 403:
      return 'Only the host PC can perform that action.'
    case 409:
      return 'That file is currently in use. Try again in a moment.'
    case 413:
      return 'File exceeds the 2 GB limit.'
    case 429:
      return 'Too many attempts. Please wait a moment and try again.'
    default:
      return fallback
  }
}

async function readApiError(response, fallback) {
  let message = ''
  try {
    const contentType = response.headers.get('content-type') ?? ''
    if (contentType.includes('application/json')) {
      const payload = await response.json()
      if (typeof payload?.message === 'string') {
        message = payload.message.trim()
      }
    }
  } catch {
    message = ''
  }

  return new ApiError(
    message || defaultMessageForStatus(response.status, fallback),
    response.status,
  )
}

function readXhrError(xhr, fallback) {
  let message = ''
  if (typeof xhr.response?.message === 'string') {
    message = xhr.response.message.trim()
  } else if (typeof xhr.responseText === 'string' && xhr.responseText.trim()) {
    try {
      const parsed = JSON.parse(xhr.responseText)
      if (typeof parsed?.message === 'string') {
        message = parsed.message.trim()
      }
    } catch {
      message = ''
    }
  }

  return new ApiError(
    message || defaultMessageForStatus(xhr.status, fallback),
    xhr.status,
  )
}

export async function fetchConnectionInfo() {
  const response = await fetch('/api/connection/info', { cache: 'no-store' })
  if (!response.ok) {
    throw await readApiError(response, 'Connection info request failed')
  }
  const data = await response.json()
  return {
    isHost: Boolean(data.isHost),
    authenticated: Boolean(data.authenticated),
    hasNetwork: Boolean(data.hasNetwork),
    ipAddress: data.ipAddress ?? '',
    url: data.url ?? '',
    pairingUrl: data.pairingUrl ?? '',
    pin: data.pin ?? '',
    maxUploadBytes:
      Number.isFinite(data.maxUploadBytes) && data.maxUploadBytes > 0
        ? data.maxUploadBytes
        : DEFAULT_MAX_UPLOAD_BYTES,
  }
}

export async function pairWithToken(token) {
  const response = await fetch('/api/auth/pair', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      ...CLIENT_HEADER,
    },
    body: JSON.stringify({ token }),
  })
  if (!response.ok) {
    throw await readApiError(
      response,
      'That pairing link expired or is invalid.',
    )
  }
  return response.json()
}

export async function pairWithPin(pin) {
  const response = await fetch('/api/auth/pair', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      ...CLIENT_HEADER,
    },
    body: JSON.stringify({ pin }),
  })
  if (!response.ok) {
    throw await readApiError(
      response,
      "That pairing code didn't match. Check the PC screen.",
    )
  }
  return response.json()
}

export async function rotatePairingCode() {
  const response = await fetch('/api/connection/rotate', {
    method: 'POST',
    headers: CLIENT_HEADER,
  })
  if (!response.ok) {
    throw await readApiError(response, "Couldn't reset the pairing code.")
  }
  return response.json()
}

export async function listSharedFiles() {
  const response = await fetch('/api/files', { cache: 'no-store' })
  if (!response.ok) {
    throw await readApiError(response, 'Could not load shared files')
  }
  return response.json()
}

export async function removeSharedFile(id) {
  const response = await fetch(`/api/files/${encodeURIComponent(id)}`, {
    method: 'DELETE',
    headers: CLIENT_HEADER,
  })
  if (!response.ok) {
    throw await readApiError(response, "Couldn't remove that file.")
  }
}

export function sharedFileDownloadUrl(id) {
  return `/api/files/${encodeURIComponent(id)}/download`
}

function postFileWithProgress(
  endpoint,
  file,
  onProgress,
  { signal, fallbackError } = {},
) {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) {
      reject(new DOMException('Upload cancelled', 'AbortError'))
      return
    }

    const xhr = new XMLHttpRequest()
    xhr.open('POST', endpoint)
    xhr.responseType = 'json'
    xhr.setRequestHeader('X-AirBridge-Request', '1')

    const onAbort = () => xhr.abort()
    signal?.addEventListener('abort', onAbort, { once: true })

    const cleanup = () => {
      signal?.removeEventListener('abort', onAbort)
    }

    xhr.upload.addEventListener('progress', (event) => {
      if (event.lengthComputable && event.total > 0) {
        onProgress(Math.min(100, Math.round((event.loaded / event.total) * 100)))
      }
    })

    xhr.addEventListener('load', () => {
      cleanup()
      if (xhr.status >= 200 && xhr.status < 300) {
        onProgress(100)
        resolve(xhr.response)
      } else {
        reject(readXhrError(xhr, fallbackError))
      }
    })

    xhr.addEventListener('error', () => {
      cleanup()
      reject(
        new ApiError(
          'Network error. Check your Wi-Fi connection and try again.',
          0,
        ),
      )
    })

    xhr.addEventListener('abort', () => {
      cleanup()
      reject(new DOMException('Upload cancelled', 'AbortError'))
    })

    const formData = new FormData()
    formData.append('files', file, file.name)
    xhr.send(formData)
  })
}

export function uploadFile(file, onProgress, options = {}) {
  return postFileWithProgress('/api/uploads', file, onProgress, {
    ...options,
    fallbackError: "Couldn't send that file.",
  })
}

export function addSharedFile(file, onProgress, options = {}) {
  return postFileWithProgress('/api/files', file, onProgress, {
    ...options,
    fallbackError: "Couldn't add that file.",
  })
}
