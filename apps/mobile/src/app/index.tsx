import { useClients } from "@/clients";
import { HomeScreen } from "@/features/home/HomeScreen";

export default function HomeRoute() {
  return <HomeScreen client={useClients().api} />;
}
