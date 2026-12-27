using System.Text;

namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// The one stylesheet of the identity host's pages (ADR-ARCH-091), served from the host's origin at <see cref="Path"/>. Its two
/// <c>:root</c> blocks hold the variables of the theme, <c>design/registry.json</c>, light by default and dark as the device
/// asks; every other rule names a colour through them only. <c>PageStylesheetTests</c> compares them with the theme.
/// </summary>
internal static class PageStylesheet
{
    /// <summary>The stylesheet's path.</summary>
    public const string Path = "/pages.css";

    /// <summary>The stylesheet, UTF-8.</summary>
    public static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Text);

    /// <summary>The stylesheet.</summary>
    internal const string Text = """
:root {
  --font-sans: ui-sans-serif, system-ui, sans-serif;
  --font-mono: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  --font-heading: ui-sans-serif, system-ui, sans-serif;
  --background: oklch(0.957 0.018 81.33);
  --foreground: oklch(0.202 0.02 52.2);
  --card: oklch(1 0 0);
  --card-foreground: oklch(0.202 0.02 52.2);
  --popover: oklch(1 0 0);
  --popover-foreground: oklch(0.202 0.02 52.2);
  --primary: oklch(0.202 0.02 52.2);
  --primary-foreground: oklch(0.957 0.018 81.33);
  --secondary: oklch(0.925 0.026 82.38);
  --secondary-foreground: oklch(0.202 0.02 52.2);
  --muted: oklch(0.925 0.026 82.38);
  --muted-foreground: oklch(0.405 0.027 62.54);
  --accent: oklch(0.925 0.026 82.38);
  --accent-foreground: oklch(0.202 0.02 52.2);
  --destructive: oklch(0.454 0.163 29.54);
  --border: oklch(0.535 0.032 67.06);
  --input: oklch(0.535 0.032 67.06);
  --ring: oklch(0.442 0.066 59.7);
  --chart-1: oklch(0.62 0.121 75.01);
  --chart-2: oklch(0.442 0.066 59.7);
  --chart-3: oklch(0.405 0.027 62.54);
  --chart-4: oklch(0.535 0.032 67.06);
  --chart-5: oklch(0.202 0.02 52.2);
  --radius: 0.625rem;
  --sidebar: oklch(0.957 0.018 81.33);
  --sidebar-foreground: oklch(0.202 0.02 52.2);
  --sidebar-primary: oklch(0.202 0.02 52.2);
  --sidebar-primary-foreground: oklch(0.957 0.018 81.33);
  --sidebar-accent: oklch(0.925 0.026 82.38);
  --sidebar-accent-foreground: oklch(0.202 0.02 52.2);
  --sidebar-border: oklch(0.535 0.032 67.06);
  --sidebar-ring: oklch(0.442 0.066 59.7);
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
  --brand: oklch(0.7223 0.1397 73.647);
  --brand-foreground: oklch(0.202 0.02 52.2);
  --link: oklch(0.442 0.066 59.7);
  --divider: oklch(0.868 0.029 79.46);
}

@media (prefers-color-scheme: dark) {
  :root {
    --background: oklch(0.161 0.013 56.12);
    --foreground: oklch(0.944 0.022 76.53);
    --card: oklch(0.205 0.018 50.43);
    --card-foreground: oklch(0.944 0.022 76.53);
    --popover: oklch(0.205 0.018 50.43);
    --popover-foreground: oklch(0.944 0.022 76.53);
    --primary: oklch(0.8102 0.1435 79.251);
    --primary-foreground: oklch(0.161 0.013 56.12);
    --secondary: oklch(0.252 0.023 51.62);
    --secondary-foreground: oklch(0.944 0.022 76.53);
    --muted: oklch(0.252 0.023 51.62);
    --muted-foreground: oklch(0.774 0.03 72.38);
    --accent: oklch(0.252 0.023 51.62);
    --accent-foreground: oklch(0.944 0.022 76.53);
    --destructive: oklch(0.712 0.181 22.84);
    --border: oklch(0.604 0.034 68.72);
    --input: oklch(0.604 0.034 68.72);
    --ring: oklch(0.8 0.074 63.73);
    --chart-1: oklch(0.6807 0.1324 73.345);
    --chart-2: oklch(0.8 0.074 63.73);
    --chart-3: oklch(0.774 0.03 72.38);
    --chart-4: oklch(0.604 0.034 68.72);
    --chart-5: oklch(0.944 0.022 76.53);
    --sidebar: oklch(0.161 0.013 56.12);
    --sidebar-foreground: oklch(0.944 0.022 76.53);
    --sidebar-primary: oklch(0.8102 0.1435 79.251);
    --sidebar-primary-foreground: oklch(0.161 0.013 56.12);
    --sidebar-accent: oklch(0.252 0.023 51.62);
    --sidebar-accent-foreground: oklch(0.944 0.022 76.53);
    --sidebar-border: oklch(0.604 0.034 68.72);
    --sidebar-ring: oklch(0.8 0.074 63.73);
    --destructive-foreground: oklch(0.161 0.013 56.12);
    --success: oklch(0.8026 0.1713 154.851);
    --success-foreground: oklch(0.161 0.013 56.12);
    --warning: oklch(0.751 0.161 46.76);
    --warning-foreground: oklch(0.161 0.013 56.12);
    --info: oklch(0.813 0.103 242.26);
    --info-foreground: oklch(0.161 0.013 56.12);
    --success-subtle: oklch(0.257 0.045 160.96);
    --warning-subtle: oklch(0.242 0.05 44.51);
    --destructive-subtle: oklch(0.252 0.06 19.3);
    --info-subtle: oklch(0.261 0.06 252.59);
    --brand: oklch(0.8102 0.1435 79.251);
    --brand-foreground: oklch(0.161 0.013 56.12);
    --link: oklch(0.8 0.074 63.73);
    --divider: oklch(0.306 0.027 57.05);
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
  margin: 0;
  background-color: var(--background);
  color: var(--foreground);
  font-family: var(--font-sans);
  font-size: 1.125rem;
  line-height: 1.5;
  overflow-wrap: break-word;
}

h1,
p {
  margin: 0;
}

h1 {
  font-family: var(--font-heading);
  font-size: 2rem;
  font-weight: 700;
  line-height: 1.2;
}

/* On a phone, one column: the product's name, then the step. */
.page {
  min-height: 100vh;
}

.brand {
  padding: 1rem;
  border-bottom: 1px solid var(--divider);
}

.product {
  font-family: var(--font-heading);
  font-size: 1.25rem;
  font-weight: 700;
}

.statement {
  display: none;
}

main {
  width: 100%;
  max-width: 34rem;
  padding: 2rem 1rem;
}

main,
form,
#stop-intro,
#stop-forms {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 1rem;
}

.footer {
  margin-top: 1rem;
  color: var(--muted-foreground);
  font-size: 1rem;
}

label {
  display: block;
  margin-bottom: 0.5rem;
  font-weight: 600;
}

input,
button {
  width: 100%;
  min-height: 3.5rem;
  border: 1px solid var(--input);
  border-radius: var(--radius);
  font: inherit;
}

input {
  padding: 0 1rem;
  background-color: var(--card);
  color: var(--card-foreground);
}

button {
  padding: 0.75rem 1rem;
  font-weight: 600;
  cursor: pointer;
}

.primary {
  border-color: var(--primary);
  background-color: var(--primary);
  color: var(--primary-foreground);
}

.secondary {
  border-color: var(--border);
  background-color: var(--background);
  color: var(--foreground);
}

@media (hover: hover) {
  .primary:hover {
    text-decoration: underline;
  }

  .secondary:hover {
    background-color: var(--muted);
  }
}

button:disabled {
  border-color: var(--border);
  background-color: var(--muted);
  color: var(--muted-foreground);
  cursor: default;
}

/* A gap, then the ring, so that the ring is never read as the control's own edge. */
input:focus-visible,
button:focus-visible {
  outline: 3px solid var(--ring);
  outline-offset: 3px;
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
  font-weight: 700;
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

.destructive > .status {
  color: var(--destructive);
}

/* On a computer, two columns separated by a fine line: the statement, then the step. */
@media (min-width: 64rem) {
  .page {
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  }

  .brand {
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 1rem;
    padding: 4rem;
    border-right: 1px solid var(--divider);
    border-bottom: 0;
  }

  .product {
    font-size: 2.25rem;
    line-height: 1.2;
  }

  .statement {
    display: block;
    max-width: 30rem;
    font-size: 1.375rem;
  }

  main {
    align-self: center;
    max-width: 38rem;
    padding: 4rem;
  }
}

@media (prefers-reduced-motion: no-preference) {
  .secondary {
    transition: background-color 120ms ease-out;
  }
}

""";
}
