using System.Text;

namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// The one stylesheet of the identity host's pages (ADR-ARCH-091), served from the host's origin at <see cref="Path"/>. Its two
/// <c>:root</c> blocks hold the variables of the theme, <c>design/registry.json</c>, light by default and dark as the device
/// asks; every other rule names a colour through them only. <c>PageStylesheetTests</c> compares them with the theme.
/// The layout, the sizes and the controls are the web application's (ADR-ARCH-092), measured on both hosts by
/// <c>apps/web/e2e/hosts-alike.spec.ts</c>: a change here is a change of its <c>page-layout.tsx</c> and <c>button.tsx</c> too.
/// </summary>
internal static class PageStylesheet
{
    /// <summary>The stylesheet's path.</summary>
    public const string Path = "/pages.css";

    /// <summary>The stylesheet, UTF-8.</summary>
    public static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Text);

    /// <summary>The stylesheet.</summary>
    internal const string Text = """
/* The fonts the theme names, from this host (PageFonts). The text is drawn in the system's font until they are there. */
@font-face {
  font-family: "DM Sans";
  font-style: normal;
  font-weight: 100 1000;
  font-display: swap;
  src: url("/fonts/dm-sans.woff2") format("woff2");
}

@font-face {
  font-family: "Instrument Sans";
  font-style: normal;
  font-weight: 400 700;
  font-display: swap;
  src: url("/fonts/instrument-sans.woff2") format("woff2");
}

:root {
  --font-sans: DM Sans, ui-sans-serif, system-ui, sans-serif;
  --font-mono: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  --font-heading: Instrument Sans, ui-sans-serif, system-ui, sans-serif;
  --background: oklch(0.97 0.004 91.45);
  --foreground: oklch(0.212 0.013 258.37);
  --card: oklch(1 0 0);
  --card-foreground: oklch(0.212 0.013 258.37);
  --popover: oklch(1 0 0);
  --popover-foreground: oklch(0.212 0.013 258.37);
  --primary: oklch(0.257 0.026 255.76);
  --primary-foreground: oklch(1 0 0);
  --secondary: oklch(0.949 0.005 95.1);
  --secondary-foreground: oklch(0.212 0.013 258.37);
  --muted: oklch(0.949 0.005 95.1);
  --muted-foreground: oklch(0.506 0.023 253.02);
  --accent: oklch(0.949 0.005 95.1);
  --accent-foreground: oklch(0.212 0.013 258.37);
  --destructive: oklch(0.454 0.163 29.54);
  --border: oklch(0.632 0.012 256.72);
  --input: oklch(0.632 0.012 256.72);
  --ring: oklch(0.429 0.162 260.61);
  --chart-1: oklch(0.535 0.114 64.45);
  --chart-2: oklch(0.429 0.162 260.61);
  --chart-3: oklch(0.506 0.023 253.02);
  --chart-4: oklch(0.632 0.012 256.72);
  --chart-5: oklch(0.212 0.013 258.37);
  --radius: 0.625rem;
  --sidebar: oklch(0.97 0.004 91.45);
  --sidebar-foreground: oklch(0.212 0.013 258.37);
  --sidebar-primary: oklch(0.257 0.026 255.76);
  --sidebar-primary-foreground: oklch(1 0 0);
  --sidebar-accent: oklch(0.949 0.005 95.1);
  --sidebar-accent-foreground: oklch(0.212 0.013 258.37);
  --sidebar-border: oklch(0.632 0.012 256.72);
  --sidebar-ring: oklch(0.429 0.162 260.61);
  --destructive-foreground: oklch(1 0 0);
  --success: oklch(0.4075 0.0884 161.414);
  --success-foreground: oklch(1 0 0);
  --warning: oklch(0.439 0.129 40.83);
  --warning-foreground: oklch(1 0 0);
  --info: oklch(0.429 0.162 260.61);
  --info-foreground: oklch(1 0 0);
  --success-subtle: oklch(0.979 0.022 160.24);
  --warning-subtle: oklch(0.974 0.015 54.93);
  --destructive-subtle: oklch(0.972 0.012 23.7);
  --info-subtle: oklch(0.974 0.013 240.95);
  --brand: oklch(0.535 0.114 64.45);
  --brand-foreground: oklch(1 0 0);
  --link: oklch(0.212 0.013 258.37);
  --divider: oklch(0.906 0.008 98.89);
}

@media (prefers-color-scheme: dark) {
  :root {
    --background: oklch(0.199 0.014 258.37);
    --foreground: oklch(0.943 0.005 95.1);
    --card: oklch(0.241 0.018 255.69);
    --card-foreground: oklch(0.943 0.005 95.1);
    --popover: oklch(0.241 0.018 255.69);
    --popover-foreground: oklch(0.943 0.005 95.1);
    --primary: oklch(0.97 0.004 91.45);
    --primary-foreground: oklch(0.212 0.013 258.37);
    --secondary: oklch(0.287 0.021 257.28);
    --secondary-foreground: oklch(0.943 0.005 95.1);
    --muted: oklch(0.287 0.021 257.28);
    --muted-foreground: oklch(0.751 0.017 253.93);
    --accent: oklch(0.287 0.021 257.28);
    --accent-foreground: oklch(0.943 0.005 95.1);
    --destructive: oklch(0.712 0.181 22.84);
    --border: oklch(0.626 0.023 254.98);
    --input: oklch(0.626 0.023 254.98);
    --ring: oklch(0.813 0.103 242.26);
    --chart-1: oklch(0.8102 0.1435 79.251);
    --chart-2: oklch(0.813 0.103 242.26);
    --chart-3: oklch(0.751 0.017 253.93);
    --chart-4: oklch(0.626 0.023 254.98);
    --chart-5: oklch(0.943 0.005 95.1);
    --sidebar: oklch(0.199 0.014 258.37);
    --sidebar-foreground: oklch(0.943 0.005 95.1);
    --sidebar-primary: oklch(0.97 0.004 91.45);
    --sidebar-primary-foreground: oklch(0.212 0.013 258.37);
    --sidebar-accent: oklch(0.287 0.021 257.28);
    --sidebar-accent-foreground: oklch(0.943 0.005 95.1);
    --sidebar-border: oklch(0.626 0.023 254.98);
    --sidebar-ring: oklch(0.813 0.103 242.26);
    --destructive-foreground: oklch(0.199 0.014 258.37);
    --success: oklch(0.8026 0.1713 154.851);
    --success-foreground: oklch(0.199 0.014 258.37);
    --warning: oklch(0.751 0.161 46.76);
    --warning-foreground: oklch(0.199 0.014 258.37);
    --info: oklch(0.813 0.103 242.26);
    --info-foreground: oklch(0.199 0.014 258.37);
    --success-subtle: oklch(0.257 0.045 160.96);
    --warning-subtle: oklch(0.242 0.05 44.51);
    --destructive-subtle: oklch(0.252 0.06 19.3);
    --info-subtle: oklch(0.261 0.06 252.59);
    --brand: oklch(0.8102 0.1435 79.251);
    --brand-foreground: oklch(0.199 0.014 258.37);
    --link: oklch(0.943 0.005 95.1);
    --divider: oklch(0.318 0.023 256.4);
  }
}

*,
*::before,
*::after {
  box-sizing: border-box;
}

/* A layout rule never shows what the stop page's script hides. */
[hidden] {
  display: none !important;
}

html {
  color-scheme: light dark;
  -webkit-text-size-adjust: 100%;
  text-size-adjust: 100%;
}

body {
  display: flex;
  flex-direction: column;
  min-height: 100vh;
  margin: 0;
  background-color: var(--background);
  color: var(--foreground);
  font-family: var(--font-sans);
  font-size: 1rem;
  line-height: 1.5;
  overflow-wrap: break-word;
  -webkit-font-smoothing: antialiased;
}

h1,
p,
ul {
  margin: 0;
  padding: 0;
}

/* The header, then the content: one box of 1024px at most, its side margins included, centred. */
.header {
  height: 4rem;
  border-bottom: 1px solid var(--divider);
}

.content,
.columns {
  width: 100%;
  max-width: 64rem;
  margin: 0 auto;
  padding: 0 1.25rem;
}

.content {
  display: flex;
  align-items: center;
  height: 100%;
}

.product {
  display: flex;
  align-items: center;
  gap: 0.625rem;
  font-family: var(--font-heading);
  font-size: 1.125rem;
  font-weight: 600;
  line-height: 1;
}

.mark {
  flex: none;
  fill: var(--foreground);
}

.mark .accent {
  fill: var(--brand);
}

.page {
  display: flex;
  flex: 1;
  flex-direction: column;
}

.columns {
  flex: 1;
}

.statement {
  display: none;
}

/* The step. Two controls one above the other are 20px apart: their areas, which extend 6px beyond each, keep 8px. */
main {
  display: flex;
  flex-direction: column;
  gap: 1.25rem;
  width: 100%;
  max-width: 24rem;
  margin: 0 auto;
  padding: 2rem 0;
}

form,
#stop-intro,
#stop-forms {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 1.25rem;
}

/* The place of the stop page's answers, while there is none. */
#stop-message:has(> #stop-status:empty) {
  margin-top: -1.25rem;
}

.heading {
  display: grid;
  gap: 0.5rem;
}

.step,
.footer {
  color: var(--muted-foreground);
  font-size: 0.875rem;
  line-height: 1.25rem;
}

h1 {
  outline: none;
  font-family: var(--font-heading);
  font-size: 1.75rem;
  font-weight: 600;
  letter-spacing: -0.02em;
  line-height: 1.2;
  overflow-wrap: anywhere;
}

#stop-status {
  outline: none;
}

.field {
  position: relative;
}

label {
  display: block;
  margin-bottom: 0.5rem;
  font-size: 0.875rem;
  font-weight: 500;
  line-height: 1.25rem;
}

/* 16px below 64rem, where a phone's browser would zoom on a smaller one. */
input {
  position: relative;
  z-index: 1;
  display: block;
  width: 100%;
  height: 2.25rem;
  padding: 0 0.625rem;
  border: 1px solid var(--input);
  border-radius: var(--radius);
  background-color: var(--card);
  color: var(--card-foreground);
  font: inherit;
}

input[aria-invalid="true"] {
  border-color: var(--destructive);
}

button {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 0.375rem;
  width: 100%;
  height: 2.25rem;
  padding: 0 0.625rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background-clip: padding-box;
  font: inherit;
  font-size: 0.875rem;
  font-weight: 500;
  line-height: 1.25rem;
}

button svg {
  flex: none;
}

.primary {
  border-color: transparent;
  background-color: var(--primary);
  color: var(--primary-foreground);
}

.secondary {
  background-color: var(--card);
  color: var(--foreground);
}

/* Where a finger is expected, the area that answers is larger than the drawing (rule 1): 48px for a button, and for a field its label too. */
@media (width < 64rem), (pointer: coarse) {
  button::after {
    position: absolute;
    top: 50%;
    left: 0;
    width: 100%;
    height: 3rem;
    transform: translateY(-50%);
    content: "";
  }

  label::after {
    position: absolute;
    inset: 0;
    content: "";
  }
}

@media (hover: hover) {
  .primary:hover {
    text-decoration: underline;
    text-underline-offset: 4px;
  }

  .secondary:hover {
    background-color: var(--muted);
  }
}

button:disabled {
  border-color: var(--border);
  background-color: var(--muted);
  color: var(--muted-foreground);
  text-decoration: none;
}

/* A gap, then the ring, so that the ring is never read as the control's own edge. */
input:focus-visible,
button:focus-visible {
  outline: 3px solid var(--ring);
  outline-offset: 2px;
}

button:focus-visible {
  border-color: var(--ring);
}

/* The room of Cloudflare's widget, kept before it loads. */
.cf-turnstile {
  min-height: 65px;
}

/* A status: its colour, its icon and its word (design/field-interface-rules.md, rule 5). */
.status {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  font-weight: 600;
}

.status svg {
  flex: none;
}

.message.success,
.message.neutral,
.message.warning,
.message.destructive {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 0.5rem;
  padding: 1rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background-color: var(--muted);
}

/* A confirmation and a neutral state: the word is in the sentence, beside the icon. */
.message.success,
.message.neutral {
  grid-template-columns: auto minmax(0, 1fr);
  align-items: start;
}

.message.success {
  border-color: var(--success);
  background-color: var(--success-subtle);
}

.success > .status {
  color: var(--success);
}

.message.warning {
  border-color: var(--warning);
  background-color: var(--warning-subtle);
}

.warning > .status {
  color: var(--warning);
}

.message.destructive {
  border-color: var(--destructive);
  background-color: var(--destructive-subtle);
}

.destructive > .status,
.error {
  color: var(--destructive);
}

/* What is wrong with a field, under it. */
.error {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr);
  gap: 0.5rem;
  margin-top: 0.5rem;
  font-size: 0.875rem;
  line-height: 1.25rem;
}

.error .status {
  align-self: start;
}

.error svg {
  width: 1.25rem;
  height: 1.25rem;
}

/* From 64rem, two columns: the statement, a fine line on its right edge, then the step at mid-height. */
@media (width >= 64rem) {
  .content,
  .columns {
    padding: 0 2.5rem;
  }

  .columns {
    display: grid;
    grid-template-columns: minmax(0, 1fr) 24rem;
    gap: 4rem;
  }

  .statement {
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    gap: 4rem;
    padding: 4rem 4rem 4rem 0;
    border-right: 1px solid var(--divider);
  }

  .claim {
    display: grid;
    gap: 1rem;
    color: var(--muted-foreground);
  }

  .claim-name {
    color: var(--brand);
    font-size: 0.875rem;
    font-weight: 600;
    line-height: 1.25rem;
  }

  .claim-title {
    color: var(--foreground);
    font-family: var(--font-heading);
    font-size: 2.125rem;
    font-weight: 600;
    letter-spacing: -0.025em;
    line-height: 1.15;
    text-wrap: balance;
  }

  .points {
    border-top: 1px solid var(--divider);
    border-bottom: 1px solid var(--divider);
    font-size: 0.875rem;
    line-height: 1.25rem;
    list-style: none;
  }

  .points li {
    padding: 0.75rem 0;
    color: var(--muted-foreground);
  }

  .points li:not(:last-child) {
    border-bottom: 1px solid var(--divider);
  }

  .point {
    color: var(--foreground);
    font-weight: 600;
  }

  main {
    justify-content: center;
    padding: 4rem 0;
  }

  h1 {
    font-size: 2rem;
  }

  input {
    font-size: 0.875rem;
  }
}

@media (prefers-reduced-motion: no-preference) {
  .secondary {
    transition: background-color 120ms ease-out;
  }
}

""";
}
