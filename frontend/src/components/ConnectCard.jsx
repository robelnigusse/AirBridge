import { useEffect, useState } from 'react'
import { QR_IMAGE_URL, rotatePairingCode } from '../api'
import { copyText } from '../utils'
import { Icon } from './Icon'

const COPY_LABELS = {
  idle: 'Copy link',
  copied: 'Copied',
  failed: 'Copy failed',
}

function AddressText({ url }) {
  const match = /^(https?:\/\/)([^/:]+)(:\d+)?(.*)$/.exec(url)
  if (!match) return url
  return (
    <>
      {match[1]}
      <wbr />
      {match[2]}
      {match[3] && (
        <>
          <wbr />
          {match[3]}
        </>
      )}
      {match[4]}
    </>
  )
}

function formatPin(pin) {
  if (!pin || pin.length !== 6) return pin
  return `${pin.slice(0, 3)} ${pin.slice(3)}`
}

export function ConnectCard({ connection, onRetry, onRotated }) {
  const [failedQrKey, setFailedQrKey] = useState('')
  const [copyState, setCopyState] = useState('idle')
  const [rotating, setRotating] = useState(false)
  const [rotateError, setRotateError] = useState('')

  const url = connection.url
  const pairingUrl = connection.pairingUrl || url
  const hasNetwork = connection.status === 'ready' && connection.hasNetwork && Boolean(url)
  const noNetwork = connection.status === 'ready' && !connection.hasNetwork
  const qrKey = `${url}|${connection.pin ?? ''}`
  const qrFailed = failedQrKey === qrKey
  const qrSrc = `${QR_IMAGE_URL}?v=${encodeURIComponent(qrKey)}`

  useEffect(() => {
    if (copyState === 'idle') return undefined
    const timer = window.setTimeout(() => setCopyState('idle'), 1800)
    return () => window.clearTimeout(timer)
  }, [copyState])

  async function handleCopy() {
    if (!pairingUrl) return
    const copied = await copyText(pairingUrl)
    setCopyState(copied ? 'copied' : 'failed')
  }

  async function handleRotate() {
    if (rotating) return
    setRotating(true)
    setRotateError('')
    try {
      const next = await rotatePairingCode()
      onRotated(next)
    } catch (err) {
      setRotateError(err.message || "Couldn't reset the code.")
    } finally {
      setRotating(false)
    }
  }

  return (
    <aside className="connect" aria-label="Connect your phone">
      <div className="connect-heading">
        <h2 className="connect-title">Connect your phone</h2>
        <p className="connect-note">
          Scan this code with your phone camera, or open the address and enter
          the pairing code. Both devices need the same local network.
        </p>
      </div>

      {hasNetwork ? (
        <>
          <div className="connect-body">
            <div className="qr-stamp">
              {qrFailed ? (
                <div className="qr-missing">
                  <Icon name="alert" size={20} />
                  <span>QR unavailable</span>
                  <button
                    type="button"
                    className="text-button"
                    onClick={() => setFailedQrKey('')}
                  >
                    Retry
                  </button>
                </div>
              ) : (
                <img
                  key={qrKey}
                  src={qrSrc}
                  alt="QR code that opens AirBridge on your phone"
                  width="128"
                  height="128"
                  onError={() => setFailedQrKey(qrKey)}
                />
              )}
            </div>
            <div className="connect-address">
              <span className="address-text">
                <AddressText url={url} />
              </span>
              {connection.pin && (
                <div className="pin-row">
                  <span className="pin-label">Code</span>
                  <span className="pin-value" aria-label={`Pairing code ${connection.pin}`}>
                    {formatPin(connection.pin)}
                  </span>
                  <button
                    type="button"
                    className="icon-button pin-rotate"
                    onClick={handleRotate}
                    disabled={rotating}
                    title="Reset pairing code and disconnect phones"
                    aria-label="Reset pairing code"
                  >
                    <Icon name="refresh" size={14} />
                  </button>
                </div>
              )}
              <button
                type="button"
                className="copy-button"
                onClick={handleCopy}
                aria-live="polite"
              >
                <Icon
                  name={copyState === 'copied' ? 'check' : 'copy'}
                  size={15}
                />
                <span>{COPY_LABELS[copyState]}</span>
              </button>
            </div>
          </div>
          {rotateError && (
            <p className="panel-error" role="alert">
              {rotateError}
            </p>
          )}
        </>
      ) : (
        <div className="connect-offline">
          {connection.status === 'loading' ? (
            <>
              <span className="spinner" aria-hidden="true" />
              <span>Finding this PC on the network…</span>
            </>
          ) : noNetwork ? (
            <>
              <Icon name="alert" size={18} />
              <div className="connect-offline-body">
                <span>
                  No local network detected. Connect this PC to Wi-Fi or
                  Ethernet.
                </span>
                <button
                  type="button"
                  className="text-button"
                  onClick={onRetry}
                >
                  Check again
                </button>
              </div>
            </>
          ) : (
            <>
              <Icon name="alert" size={18} />
              <div className="connect-offline-body">
                <span>
                  The backend isn&apos;t running, so there&apos;s no QR code or
                  address yet.
                </span>
                <button
                  type="button"
                  className="text-button"
                  onClick={onRetry}
                >
                  Try again
                </button>
              </div>
            </>
          )}
        </div>
      )}
    </aside>
  )
}
