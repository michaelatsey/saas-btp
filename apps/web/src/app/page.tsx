import { SignInStateCard } from "@/features/access-platform/sign-in-state";
import { ServiceStatusCard } from "@/features/service-status/service-status-card";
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
      <SignInStateCard />
      <ServiceStatusCard />
    </main>
  );
}
