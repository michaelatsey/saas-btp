import type { Metadata } from "next";

import { TooltipProvider } from "@/components/ui/tooltip";
import { ThemeProvider } from "@/components/theme-provider";
import { PRODUCT_NAME } from "@/lib/product";

import "@/components/fonts/fonts.css";
import "./globals.css";

export const metadata: Metadata = {
  title: PRODUCT_NAME,
  description: "Le suivi des chantiers : contrôles sécurité, non-conformités et actions à mener.",
};

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    // next-themes sets the `dark` class on <html> before React hydrates it.
    <html lang="fr" className="h-full antialiased" suppressHydrationWarning>
      <body className="flex min-h-full flex-col">
        <ThemeProvider attribute="class" defaultTheme="system" enableSystem disableTransitionOnChange>
          <TooltipProvider>{children}</TooltipProvider>
        </ThemeProvider>
      </body>
    </html>
  );
}
