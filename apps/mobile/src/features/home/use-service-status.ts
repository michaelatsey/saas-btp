import type { Client } from "@saas-btp/api-client/client";
import { useCallback, useEffect, useRef, useState } from "react";

import { type ApiStatus, readApiStatus } from "./api-status";
import type { ServiceState } from "./service-status";

export type ReadStatus = (client: Client) => Promise<ApiStatus>;

/** The service's state, read once the screen is shown, and the action that reads it again. */
export function useServiceStatus(client: Client, readStatus: ReadStatus = readApiStatus) {
  const [service, setService] = useState<ServiceState>("checking");
  const shown = useRef(true);

  // A reading that fails in any way is "unavailable", so the screen never stays on "checking".
  const read = useCallback(() => readStatus(client).catch((): ApiStatus => "unavailable"), [client, readStatus]);

  // The first reading, once the screen is shown: the state starts as "checking".
  useEffect(() => {
    shown.current = true;
    void read().then((status) => shown.current && setService(status));
    return () => {
      shown.current = false;
    };
  }, [read]);

  const check = useCallback(async () => {
    setService("checking");
    const status = await read();
    if (shown.current) setService(status);
  }, [read]);

  return { service, check };
}
