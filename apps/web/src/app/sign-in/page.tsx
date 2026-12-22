import type { Metadata } from "next";

import { SignInCard } from "@/features/access-platform/sign-in-card";
import { PRODUCT_NAME } from "@/lib/product";

export const metadata: Metadata = { title: `Se connecter - ${PRODUCT_NAME}` };

export default function SignInPage({ searchParams }: PageProps<"/sign-in">) {
  return (
    <main className="mx-auto flex w-full max-w-xl flex-1 flex-col gap-6 px-4 py-8">
      <header className="flex flex-col gap-2">
        <p className="text-base font-semibold text-muted-foreground">{PRODUCT_NAME}</p>
        <h1 className="text-3xl font-bold">Se connecter</h1>
      </header>
      <SignInCard searchParams={searchParams} />
    </main>
  );
}
