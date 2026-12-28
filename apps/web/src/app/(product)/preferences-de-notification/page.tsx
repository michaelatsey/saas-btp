import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/preferences-de-notification");

export default function NotificationPreferencesPage() {
  return <EntryPage path="/preferences-de-notification" />;
}
