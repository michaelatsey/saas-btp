/** The product's mark, provisional until the logo is decided (ADR-ARCH-063 decision 7). */
export function Mark() {
  return (
    <svg data-mark="" viewBox="0 0 20 20" width="20" height="20" aria-hidden="true" className="shrink-0 fill-foreground">
      <rect x="1" y="11" width="4" height="8" rx="1" />
      <rect x="8" y="6" width="4" height="13" rx="1" />
      <rect x="15" y="1" width="4" height="18" rx="1" className="fill-brand" />
    </svg>
  );
}
