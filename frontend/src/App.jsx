import { useEffect, useState } from 'react'
import { fetchConnectionInfo } from './api'
import { ConnectCard } from './components/ConnectCard'
import { FilesPanel } from './components/FilesPanel'
import { Icon } from './components/Icon'
import { Logo } from './components/Logo'
import { SendPanel } from './components/SendPanel'
import './App.css'

const isHost = ['localhost', '127.0.0.1', '::1'].includes(
  window.location.hostname,
)

export default function App() {
  const [connection, setConnection] = useState({
    status: 'loading',
    ipAddress: '',
    url: '',
  })

  useEffect(() => {
    let active = true
    fetchConnectionInfo()
      .then((info) => {
        if (active) setConnection({ status: 'ready', ...info })
      })
      .catch(() => {
        if (active) {
          setConnection({ status: 'error', ipAddress: '', url: '' })
        }
      })
    return () => {
      active = false
    }
  }, [])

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
        <section className="intro">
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
          <ConnectCard connection={connection} />
        </section>

        <div className="workbench">
          <SendPanel />
          <FilesPanel isHost={isHost} />
        </div>
      </main>
    </div>
  )
}

function ConnectionChip({ connection }) {
  if (connection.status === 'ready') {
    return (
      <div className="status-chip is-online" role="status">
        <span className="status-dot" aria-hidden="true" />
        <span className="status-text">On Wi-Fi</span>
        {connection.ipAddress && (
          <span className="status-ip">{connection.ipAddress}</span>
        )}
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
