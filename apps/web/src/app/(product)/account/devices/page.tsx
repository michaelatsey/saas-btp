import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/account/devices");

export default function DevicesPage() {
  return <EntryPage path="/account/devices" />;
}
