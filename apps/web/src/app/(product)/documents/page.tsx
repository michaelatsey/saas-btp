import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/documents");

export default function DocumentsPage() {
  return <EntryPage path="/documents" />;
}
