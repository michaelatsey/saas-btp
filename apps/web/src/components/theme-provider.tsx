"use client";

import { ThemeProvider as NextThemesProvider } from "next-themes";
import type { ComponentProps } from "react";

// The light and dark themes follow the device's setting (shadcn/ui's Next.js dark mode, through
// next-themes): the class `dark` on <html> selects the item's `.dark` values.
export function ThemeProvider(props: ComponentProps<typeof NextThemesProvider>) {
  return <NextThemesProvider {...props} />;
}
