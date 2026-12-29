import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/roles");

export default function RolesPage() {
  return <EntryPage path="/roles" />;
}
