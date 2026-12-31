import { useState } from 'react'
import { pairWithPin } from '../api'
import { Icon } from './Icon'

export function PairingCard({ initialError = '', onPaired }) {
  const [pin, setPin] = useState('')
  const [error, setError] = useState(initialError)
  const [submitting, setSubmitting] = useState(false)

  async function handleSubmit(event) {
    event.preventDefault()
    const digits = pin.replace(/\D/g, '')
    if (digits.length !== 6) {
      setError('Enter the 6-digit code shown on the PC.')
      return
    }

    setSubmitting(true)
    setError('')
    try {
      await pairWithPin(digits)
      onPaired()
    } catch (err) {
      setError(err.message || "That pairing code didn't match.")
    } finally {
      setSubmitting(false)
    }
  }

  function handleChange(event) {
    const digits = event.target.value.replace(/\D/g, '').slice(0, 6)
    setPin(digits)
    if (error) setError('')
  }

  return (
    <section className="panel pairing-card" aria-labelledby="pairing-title">
      <div className="pairing-icon">
        <Icon name="shield" size={26} />
      </div>
      <div className="pairing-copy">
        <h2 id="pairing-title" className="panel-title">
          Enter pairing code
        </h2>
        <p className="panel-note">
          Type the 6-digit code shown on the AirBridge PC window, or scan its QR
          code to connect automatically.
        </p>
      </div>

      <form className="pairing-form" onSubmit={handleSubmit}>
        <label htmlFor="pairing-pin-input" className="visually-hidden">
          6-digit pairing code
        </label>
        <input
          id="pairing-pin-input"
          className="pairing-input"
          type="text"
          inputMode="numeric"
          autoComplete="one-time-code"
          placeholder="000000"
          value={pin}
          onChange={handleChange}
          maxLength={6}
          autoFocus
          disabled={submitting}
        />
        <button
          type="submit"
          className="primary-button pairing-submit"
          disabled={submitting || pin.length !== 6}
        >
          {submitting ? 'Connecting…' : 'Connect'}
        </button>
      </form>

      {error && (
        <p className="panel-error" role="alert">
          {error}
        </p>
      )}
    </section>
  )
}
