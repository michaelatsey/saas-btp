import type { Metadata } from "next";

import { SignInCompletion } from "@/features/access-platform/sign-in-completion";
import { PRODUCT_NAME } from "@/lib/product";

export const metadata: Metadata = { title: `Connexion en cours - ${PRODUCT_NAME}` };

export default function SignInCompletePage() {
  return (
    <main className="mx-auto flex w-full max-w-xl flex-1 flex-col gap-6 px-4 py-8">
      <header className="flex flex-col gap-2">
        <p className="text-base font-semibold text-muted-foreground">{PRODUCT_NAME}</p>
        <h1 className="text-3xl font-bold">Connexion en cours</h1>
      </header>
      <SignInCompletion />
    </main>
  );
}
