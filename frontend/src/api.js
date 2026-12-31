export const QR_IMAGE_URL = '/api/connection/qr'

export async function fetchConnectionInfo() {
  const response = await fetch('/api/connection/info')
  if (!response.ok) {
    throw new Error('Connection info request failed')
  }
  const data = await response.json()
  return {
    ipAddress: data.ipAddress ?? data.IpAddress ?? '',
    url: data.url ?? data.Url ?? '',
  }
}

export async function listSharedFiles() {
  const response = await fetch('/api/files')
  if (!response.ok) {
    throw new Error('Could not load shared files')
  }
  return response.json()
}

export async function addSharedFiles(fileList) {
  const formData = new FormData()
  Array.from(fileList).forEach((file) => {
    formData.append('files', file, file.name)
  })
  const response = await fetch('/api/files', {
    method: 'POST',
    body: formData,
  })
  if (!response.ok) {
    throw new Error('Could not add files')
  }
  return response.json()
}

export async function removeSharedFile(id) {
  const response = await fetch(`/api/files/${encodeURIComponent(id)}`, {
    method: 'DELETE',
  })
  if (!response.ok) {
    throw new Error('Could not remove file')
  }
}

export function sharedFileDownloadUrl(id) {
  return `/api/files/${encodeURIComponent(id)}/download`
}

export function uploadFile(file, onProgress) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest()
    xhr.open('POST', '/api/uploads')
    xhr.responseType = 'json'

    xhr.upload.addEventListener('progress', (event) => {
      if (event.lengthComputable) {
        onProgress(Math.min(100, Math.round((event.loaded / event.total) * 100)))
      }
    })

    xhr.addEventListener('load', () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        onProgress(100)
        resolve(xhr.response)
      } else {
        reject(new Error('Upload failed'))
      }
    })
    xhr.addEventListener('error', () => reject(new Error('Upload failed')))
    xhr.addEventListener('abort', () => reject(new Error('Upload aborted')))

    const formData = new FormData()
    formData.append('files', file, file.name)
    xhr.send(formData)
  })
}
