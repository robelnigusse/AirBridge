import { useCallback, useEffect, useState } from 'react'
import {
  DEFAULT_MAX_UPLOAD_BYTES,
  fetchConnectionInfo,
  pairWithToken,
} from './api'
import { ConnectCard } from './components/ConnectCard'
import { FilesPanel } from './components/FilesPanel'
import { Icon } from './components/Icon'
import { Logo } from './components/Logo'
import { PairingCard } from './components/PairingCard'
import { SendPanel } from './components/SendPanel'
import './App.css'

const INITIAL_CONNECTION = {
  status: 'loading',
  isHost: false,
  authenticated: false,
  hasNetwork: false,
  ipAddress: '',
  url: '',
  pairingUrl: '',
  pin: '',
  maxUploadBytes: DEFAULT_MAX_UPLOAD_BYTES,
}

export default function App() {
  const [connection, setConnection] = useState(INITIAL_CONNECTION)
  const [pairError, setPairError] = useState('')

  const loadConnection = useCallback(async ({ showLoading = false } = {}) => {
    if (showLoading) {
      setConnection((current) => ({ ...current, status: 'loading' }))
    }
    try {
      const info = await fetchConnectionInfo()
      setConnection({ status: 'ready', ...info })
    } catch {
      setConnection((current) => ({
        ...current,
        status: 'error',
        hasNetwork: false,
        ipAddress: '',
        url: '',
        pairingUrl: '',
        pin: '',
      }))
    }
  }, [])

  useEffect(() => {
    let active = true

    async function bootstrap() {
      const params = new URLSearchParams(window.location.search)
      const token = params.get('token')
      if (token) {
        params.delete('token')
        const query = params.toString()
        const cleanUrl = `${window.location.pathname}${query ? `?${query}` : ''}${window.location.hash}`
        window.history.replaceState({}, '', cleanUrl)

        try {
          await pairWithToken(token)
        } catch (err) {
          if (active) {
            setPairError(
              err?.message ||
                'That pairing link expired or is invalid. Enter the 6-digit code shown on the PC.',
            )
          }
        }
      }

      if (active) {
        await loadConnection({ showLoading: false })
      }
    }

    bootstrap()
    return () => {
      active = false
    }
  }, [loadConnection])

  useEffect(() => {
    const interval = window.setInterval(() => {
      if (document.visibilityState === 'visible') {
        loadConnection({ showLoading: false })
      }
    }, 10000)
    return () => window.clearInterval(interval)
  }, [loadConnection])

  useEffect(() => {
    function blockFileNavigation(event) {
      event.preventDefault()
    }
    window.addEventListener('dragover', blockFileNavigation)
    window.addEventListener('drop', blockFileNavigation)
    return () => {
      window.removeEventListener('dragover', blockFileNavigation)
      window.removeEventListener('drop', blockFileNavigation)
    }
  }, [])

  const handleUnauthorized = useCallback(() => {
    setPairError('Session expired. Enter the pairing code shown on the PC.')
    loadConnection({ showLoading: false })
  }, [loadConnection])

  const handlePaired = useCallback(() => {
    setPairError('')
    loadConnection({ showLoading: true })
  }, [loadConnection])

  const handleRotated = useCallback((next) => {
    setConnection((current) => ({
      ...current,
      hasNetwork: Boolean(next.hasNetwork),
      ipAddress: next.ipAddress ?? current.ipAddress,
      url: next.url ?? current.url,
      pairingUrl: next.pairingUrl ?? current.pairingUrl,
      pin: next.pin ?? current.pin,
    }))
  }, [])

  const isHost = connection.isHost
  const needsPairing = connection.status === 'ready' && !connection.authenticated
  const showWorkbench =
    connection.status === 'ready' && connection.authenticated

  return (
    <div className="app">
      <div className="airmail-band" aria-hidden="true" />

      <header className="topbar">
        <a className="brand" href="/" aria-label="AirBridge home">
          <Logo size={30} />
          <span className="brand-name">AirBridge</span>
        </a>
        <ConnectionChip connection={connection} />
      </header>

      <main className="main">
        <section className={isHost || !showWorkbench ? 'intro' : 'intro is-compact'}>
          <div className="intro-copy">
            <h1 className="headline">Files across the room.</h1>
            <p className="lede">
              Send files from your phone to this PC, and pick up whatever this
              PC shares. Everything stays on your own Wi-Fi.
            </p>
            <ul className="facts">
              <li>
                <Icon name="shield" size={17} />
                <span>Local network only</span>
              </li>
              <li>
                <Icon name="phone" size={17} />
                <span>No app on your phone</span>
              </li>
            </ul>
          </div>
          {(isHost || connection.status !== 'ready') && (
            <ConnectCard
              connection={connection}
              onRetry={() => loadConnection({ showLoading: true })}
              onRotated={handleRotated}
            />
          )}
        </section>

        {needsPairing && (
          <PairingCard initialError={pairError} onPaired={handlePaired} />
        )}

        {showWorkbench && (
          <div className="workbench">
            <SendPanel
              maxUploadBytes={connection.maxUploadBytes}
              onUnauthorized={handleUnauthorized}
            />
            <FilesPanel
              isHost={isHost}
              maxUploadBytes={connection.maxUploadBytes}
              onUnauthorized={handleUnauthorized}
            />
          </div>
        )}
      </main>
    </div>
  )
}

function ConnectionChip({ connection }) {
  if (connection.status === 'ready' && connection.authenticated) {
    if (connection.hasNetwork) {
      return (
        <div className="status-chip is-online" role="status">
          <span className="status-dot" aria-hidden="true" />
          <span className="status-text">Online</span>
          {connection.ipAddress && (
            <span className="status-ip">{connection.ipAddress}</span>
          )}
        </div>
      )
    }

    return (
      <div className="status-chip is-offline" role="status">
        <span className="status-dot" aria-hidden="true" />
        <span className="status-text">No local network</span>
      </div>
    )
  }

  if (connection.status === 'ready' && !connection.authenticated) {
    return (
      <div className="status-chip" role="status">
        <span className="status-dot" aria-hidden="true" />
        <span className="status-text">Pairing required</span>
      </div>
    )
  }

  if (connection.status === 'loading') {
    return (
      <div className="status-chip" role="status">
        <span className="status-dot is-loading" aria-hidden="true" />
        <span className="status-text">Locating host…</span>
      </div>
    )
  }

  return (
    <div className="status-chip is-offline" role="status">
      <span className="status-dot" aria-hidden="true" />
      <span className="status-text">Host offline</span>
    </div>
  )
}
