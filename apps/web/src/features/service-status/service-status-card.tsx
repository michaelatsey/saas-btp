import { Suspense } from "react";

import { Card, CardContent, CardFooter, CardHeader, CardTitle } from "@/components/ui/card";

import { ApiStatus, ApiStatusPending } from "./api-status";
import { RecheckButton } from "./recheck-button";

export function ServiceStatusCard() {
  return (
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
  );
}
