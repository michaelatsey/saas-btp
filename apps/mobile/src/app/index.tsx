import { useRouter } from "expo-router";

import { useClients } from "@/clients";
import { AccountCard } from "@/features/access-platform/AccountCard";
import { HomeScreen } from "@/features/home/HomeScreen";
import { useSession } from "@/session/session-context";

export default function HomeRoute() {
  const router = useRouter();
  const { view } = useSession();
  return (
    <HomeScreen
      client={useClients().api}
      account={<AccountCard account={view.account} ended={view.signIn === "ended"} onSignIn={() => router.navigate("/sign-in")} />}
    />
  );
}
