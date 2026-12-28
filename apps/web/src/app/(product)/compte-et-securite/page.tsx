import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/compte-et-securite");

export default function AccountSecurityPage() {
  return <EntryPage path="/compte-et-securite" />;
}
