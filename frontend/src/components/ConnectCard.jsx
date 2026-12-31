import { useEffect, useState } from 'react'
import { QR_IMAGE_URL } from '../api'
import { copyText } from '../utils'
import { Icon } from './Icon'

const COPY_LABELS = {
  idle: 'Copy address',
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

export function ConnectCard({ connection }) {
  const [qrFailed, setQrFailed] = useState(false)
  const [copyState, setCopyState] = useState('idle')
  const url = connection.url
  const ready = connection.status === 'ready' && Boolean(url)

  useEffect(() => {
    if (copyState === 'idle') return undefined
    const timer = window.setTimeout(() => setCopyState('idle'), 1800)
    return () => window.clearTimeout(timer)
  }, [copyState])

  async function handleCopy() {
    if (!url) return
    const copied = await copyText(url)
    setCopyState(copied ? 'copied' : 'failed')
  }

  return (
    <aside className="connect" aria-label="Connect your phone">
      <div className="connect-heading">
        <h2 className="connect-title">Connect your phone</h2>
        <p className="connect-note">
          Scan this code with your phone camera, or open the address in its
          browser. Both devices need the same Wi-Fi.
        </p>
      </div>

      {ready ? (
        <div className="connect-body">
          <div className="qr-stamp">
            {qrFailed ? (
              <div className="qr-missing">
                <Icon name="alert" size={20} />
                <span>QR unavailable</span>
              </div>
            ) : (
              <img
                src={QR_IMAGE_URL}
                alt="QR code that opens AirBridge on your phone"
                width="128"
                height="128"
                onError={() => setQrFailed(true)}
              />
            )}
          </div>
          <div className="connect-address">
            <span className="address-text">
              <AddressText url={url} />
            </span>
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
      ) : (
        <div className="connect-offline">
          {connection.status === 'loading' ? (
            <>
              <span className="spinner" aria-hidden="true" />
              <span>Finding this PC on the network…</span>
            </>
          ) : (
            <>
              <Icon name="alert" size={18} />
              <span>
                The backend isn&apos;t running, so there&apos;s no QR code or
                address yet.
              </span>
            </>
          )}
        </div>
      )}
    </aside>
  )
}
