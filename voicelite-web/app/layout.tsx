import type { Metadata } from "next";
import { Geist, Geist_Mono } from "next/font/google";
import "./globals.css";
import { ThemeProvider } from "@/components/theme-provider";
import "@/lib/env-validation"; // Validate environment on app startup

const geistSans = Geist({
  variable: "--font-geist-sans",
  subsets: ["latin"],
});

const geistMono = Geist_Mono({
  variable: "--font-geist-mono",
  subsets: ["latin"],
});

export const metadata: Metadata = {
  title: "VoiceLite: dictation for Windows that runs on your PC",
  description: "Dictation for Windows. Press a key, talk, and VoiceLite types what you said into whatever app you're in. It runs on your own PC, with no account.",
  authors: [{ name: "VoiceLite Team" }],
  creator: "VoiceLite",
  publisher: "VoiceLite",
  metadataBase: new URL("https://voicelite.app"),
  openGraph: {
    title: "VoiceLite: dictation for Windows that runs on your PC",
    description: "Dictation for Windows. Press a key, talk, and VoiceLite types what you said into whatever app you're in. It runs on your own PC, with no account.",
    type: "website",
    locale: "en_US",
    url: "https://voicelite.app",
    siteName: "VoiceLite",
    images: [
      {
        url: "/og-image.png",
        width: 1200,
        height: 630,
        alt: "VoiceLite",
      },
    ],
  },
  twitter: {
    card: "summary_large_image",
    title: "VoiceLite: dictation for Windows that runs on your PC",
    description: "Dictation for Windows. Press a key, talk, and VoiceLite types what you said into whatever app you're in. It runs on your own PC, with no account.",
    images: ["/og-image.png"],
    creator: "@voicelite",
  },
  robots: {
    index: true,
    follow: true,
    googleBot: {
      index: true,
      follow: true,
      "max-video-preview": -1,
      "max-image-preview": "large",
      "max-snippet": -1,
    },
  },
  alternates: {
    canonical: "https://voicelite.app",
  },
  category: "productivity",
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="en" data-scroll-behavior="smooth" suppressHydrationWarning>
      <body className={`${geistSans.variable} ${geistMono.variable} antialiased`}>
        <ThemeProvider>{children}</ThemeProvider>
      </body>
    </html>
  );
}