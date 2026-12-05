import { Suspense } from "react";

import { ApiStatus, ApiStatusPending } from "@/components/api-status";
import { RecheckButton } from "@/components/recheck-button";
import { Card, CardContent, CardFooter, CardHeader, CardTitle } from "@/components/ui/card";
import { PRODUCT_NAME } from "@/lib/product";

export default function Home() {
  return (
    <main className="mx-auto flex w-full max-w-xl flex-1 flex-col gap-6 px-4 py-8">
      <header className="flex flex-col gap-2">
        <p className="text-base font-semibold text-muted-foreground">{PRODUCT_NAME}</p>
        <h1 className="text-3xl font-bold">Bienvenue</h1>
        <p className="text-lg">
          Suivez vos chantiers au même endroit : contrôles sécurité, non-conformités et actions à mener.
        </p>
      </header>
      <Card>
        <CardHeader>
          <CardTitle>
            <h2 className="text-xl font-semibold">État du service</h2>
          </CardTitle>
        </CardHeader>
        <CardContent>
          <Suspense fallback={<ApiStatusPending />}>
            <ApiStatus />
          </Suspense>
        </CardContent>
        <CardFooter className="bg-card">
          <RecheckButton />
        </CardFooter>
      </Card>
    </main>
  );
}
