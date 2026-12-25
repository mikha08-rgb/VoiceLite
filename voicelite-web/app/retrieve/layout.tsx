import type { Metadata } from 'next';

// The page itself is a client component, which cannot export metadata.
export const metadata: Metadata = {
  title: 'Lost your license? - VoiceLite',
  alternates: { canonical: '/retrieve' },
  description: 'Enter the email you used to buy VoiceLite Pro and we will send your license key again.',
};

export default function RetrieveLayout({ children }: { children: React.ReactNode }) {
  return children;
}
