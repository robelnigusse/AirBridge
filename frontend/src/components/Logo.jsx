export function Logo({ size = 30 }) {
  return (
    <svg
      className="logo-mark"
      width={size}
      height={size}
      viewBox="0 0 32 32"
      fill="none"
      aria-hidden="true"
    >
      <path
        d="M4.5 23.5C4.5 14.5 9.4 9.5 16 9.5s11.5 5 11.5 14"
        stroke="currentColor"
        strokeWidth="2.4"
        strokeLinecap="round"
      />
      <path
        d="M11 23.5h10"
        stroke="currentColor"
        strokeWidth="2.4"
        strokeLinecap="round"
        opacity="0.3"
      />
      <circle cx="4.5" cy="23.5" r="2.9" fill="currentColor" />
      <circle cx="27.5" cy="23.5" r="2.9" className="logo-mark-accent" />
    </svg>
  )
}
