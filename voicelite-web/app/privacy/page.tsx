import type { Metadata } from "next";

export const metadata: Metadata = {
  title: "Privacy Policy - VoiceLite",
  alternates: { canonical: "/privacy" },
  description: "VoiceLite privacy policy: your voice is processed on your own PC and never uploaded. What we collect, which services we use, and your rights.",
};

export default function PrivacyPolicy() {
  return (
    <div className="min-h-screen bg-gray-50 py-12 px-6">
      <div className="max-w-4xl mx-auto bg-white rounded-lg shadow-md p-8">
        <h1 className="text-4xl font-bold text-gray-900 mb-6">Privacy Policy</h1>
        <p className="text-sm text-gray-500 mb-8">Last Updated: December 2026</p>

        <div className="prose prose-gray max-w-none">
          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">1. Introduction</h2>
            <p className="text-gray-700 mb-4">
              VoiceLite ("we," "our," or "us") is committed to protecting your privacy. This Privacy Policy
              explains how we collect, use, and safeguard your information when you use our VoiceLite
              desktop application and website (voicelite.app).
            </p>
            <p className="text-gray-700">
              <strong>Key Privacy Commitment:</strong> VoiceLite processes all voice data on your own
              computer. Your voice recordings never leave your device and are automatically deleted
              after transcription. The app goes online to download its speech models, to check for
              updates, and to activate a Pro license. It does not send your voice or your dictated text
              when it does.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">2. Information We Collect</h2>

            <h3 className="text-xl font-semibold text-gray-800 mb-3">2.1 Information Processed Locally (Never Sent to Us)</h3>
            <p className="text-gray-700 mb-4">
              The following data is processed entirely on your device and never transmitted to our servers:
            </p>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li><strong>Voice recordings:</strong> Temporary audio files are created during transcription and deleted right after transcription. If VoiceLite crashes or cannot delete one, it removes the file later, while it is running, once the file is more than 30 minutes old</li>
              <li><strong>Transcribed text:</strong> VoiceLite does not send your text anywhere. The app keeps a history of recent dictations on your PC, up to 250 items. Items older than 7 days are removed when VoiceLite starts, and you can delete them at any time. If the settings file is ever damaged, VoiceLite keeps a copy of it on your PC, which can include that history. The copy is removed after 30 days, or when you clear your history with Ctrl+Shift+Delete</li>
              <li><strong>Clipboard:</strong> VoiceLite uses the Windows clipboard to put text into your apps, which replaces what you had copied. It clears the text about 2 seconds after typing it, or after 30 seconds when the text is only left there for you to paste. If VoiceLite closes or a paste fails before then, the text can stay on the clipboard. If you have turned on clipboard history or clipboard sync in Windows, Windows may keep a copy or sync it to your other devices. You can turn both off in Windows Settings, under System, Clipboard</li>
              <li><strong>Application settings:</strong> Hotkey preferences, model selection, and UI settings stored in %LOCALAPPDATA%\VoiceLite\</li>
              <li><strong>Local logs:</strong> The app logs errors and basic activity, such as when you dictated and how long the text was, to %LOCALAPPDATA%\VoiceLite\logs\ for troubleshooting. It does not log what you said. These logs are stored only on your device and are never transmitted to our servers. You can delete log files at any time.</li>
            </ul>

            <h3 className="text-xl font-semibold text-gray-800 mb-3">2.2 Information We Collect (Pro Version Only)</h3>
            <p className="text-gray-700 mb-4">
              If you purchase VoiceLite Pro, we collect:
            </p>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li><strong>Payment information:</strong> Processed securely by Stripe (we never see your full credit card details)</li>
              <li><strong>Email address:</strong> For license delivery, receipts, and support communications</li>
              <li><strong>License activation data:</strong> To prevent license sharing, we collect:
                <ul className="list-disc pl-6 mt-2 space-y-1">
                  <li>Your CPU, motherboard and BIOS identifiers, combined and hashed with SHA-256. Only the hashes are sent, never the original identifiers</li>
                  <li>Your Windows computer name</li>
                </ul>
              </li>
            </ul>

            <h3 className="text-xl font-semibold text-gray-800 mb-3">2.3 Website</h3>
            <p className="text-gray-700 mb-4">
              Our website does not use analytics or tracking cookies. Like any website, our servers see your IP
              address. We use it to limit abuse, and may keep it with records of license activity. If you send us feedback through the website, we receive your
              message, your browser type, the address of the page you sent it from (including any VoiceLite or
              Windows version in that address), and your email address if you choose to give it.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">3. How We Use Your Information</h2>
            <p className="text-gray-700 mb-4">We use collected information only for:</p>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li><strong>License Management:</strong> Processing payments, managing Pro licenses, sending receipts</li>
              <li><strong>Customer Support:</strong> Responding to inquiries and troubleshooting issues</li>
              <li><strong>Product Improvements:</strong> Reading the feedback you choose to send us</li>
              <li><strong>Legal Compliance:</strong> Complying with applicable laws and regulations</li>
            </ul>
            <p className="text-gray-700">
              We will <strong>never</strong> sell, rent, or share your personal information with third parties for
              marketing purposes.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">4. Data Storage and Security</h2>
            <p className="text-gray-700 mb-4">
              <strong>Voice Data:</strong> Never stored. Temporary audio files are deleted immediately after
              transcription (typically within seconds).
            </p>
            <p className="text-gray-700 mb-4">
              <strong>Payment Data:</strong> Handled exclusively by Stripe, a PCI-DSS Level 1 certified payment
              processor. We never store your payment card details.
            </p>
            <p className="text-gray-700 mb-4">
              <strong>Account Data:</strong> Email addresses and license information are stored securely
              with industry-standard encryption.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">5. Third-Party Services</h2>
            <p className="text-gray-700 mb-4">We use the following third-party services:</p>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li>
                <strong>Stripe:</strong> Payment processing (
                <a href="https://stripe.com/privacy" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  Stripe Privacy Policy
                </a>)
              </li>
              <li>
                <strong>Resend:</strong> Transactional email delivery (license keys and receipts) (
                <a href="https://resend.com/legal/privacy-policy" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  Resend Privacy Policy
                </a>)
              </li>
              <li>
                <strong>GitHub:</strong> The app downloads its speech model and updates from GitHub. It checks there
                for a new version when it starts and every 24 hours while it runs, unless you turn this off in settings. GitHub sees your IP address when it does (
                <a href="https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  GitHub Privacy Statement
                </a>)
              </li>
              <li>
                <strong>Vercel:</strong> Hosts our website and license server, and sees your IP address when you or the app connect to them (
                <a href="https://vercel.com/legal/privacy-notice" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  Vercel Privacy Notice
                </a>)
              </li>
              <li>
                <strong>Supabase:</strong> Hosts our database, which holds license records (email address, license key, device hashes, computer name, IP address) and website feedback (
                <a href="https://supabase.com/privacy" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  Supabase Privacy Policy
                </a>)
              </li>
              <li>
                <strong>Upstash:</strong> Limits repeated requests to our website and license server, using your IP address and, for license checks, your license key (
                <a href="https://upstash.com/trust/privacy.pdf" className="text-blue-600 hover:underline" target="_blank" rel="noopener noreferrer">
                  Upstash Privacy Policy
                </a>)
              </li>
            </ul>
            <p className="text-gray-700">
              These services have their own privacy policies. We only share the minimum information necessary
              to provide our services.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">6. Your Rights (GDPR Compliance)</h2>
            <p className="text-gray-700 mb-4">
              If you are in the European Economic Area (EEA) or other jurisdictions with data protection laws,
              you have the following rights:
            </p>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li><strong>Access:</strong> Request a copy of your personal data</li>
              <li><strong>Correction:</strong> Update or correct inaccurate information</li>
              <li><strong>Deletion:</strong> Request deletion of your account and associated data</li>
              <li><strong>Portability:</strong> Receive your data in a machine-readable format</li>
              <li><strong>Objection:</strong> Object to processing of your data for specific purposes</li>
            </ul>
            <p className="text-gray-700">
              To exercise these rights, email us at{' '}
              <a href="mailto:basementhustlellc@gmail.com" className="text-blue-600 hover:underline">
                basementhustlellc@gmail.com
              </a>
              . We will respond within 30 days.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">7. Data Retention</h2>
            <ul className="list-disc pl-6 mb-4 text-gray-700 space-y-2">
              <li><strong>Voice recordings:</strong> Deleted immediately after transcription (never stored)</li>
              <li><strong>License data:</strong> Retained while your license is active, plus 7 years for tax/legal compliance</li>
              <li><strong>Account data:</strong> Deleted within 30 days of account closure upon request</li>
            </ul>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">8. Children's Privacy</h2>
            <p className="text-gray-700">
              VoiceLite is not intended for users under 13 years old. We do not knowingly collect personal
              information from children. If you believe we have collected data from a child, contact us
              immediately at{' '}
              <a href="mailto:basementhustlellc@gmail.com" className="text-blue-600 hover:underline">
                basementhustlellc@gmail.com
              </a>
              .
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">9. Changes to This Policy</h2>
            <p className="text-gray-700">
              We may update this Privacy Policy from time to time. We will notify Pro users of significant
              changes via email. Continued use of VoiceLite after changes constitutes acceptance of the
              updated policy.
            </p>
          </section>

          <section className="mb-8">
            <h2 className="text-2xl font-semibold text-gray-900 mb-4">10. Contact Us</h2>
            <p className="text-gray-700 mb-4">
              If you have questions about this Privacy Policy or our data practices:
            </p>
            <p className="text-gray-700">
              <strong>Email:</strong>{' '}
              <a href="mailto:basementhustlellc@gmail.com" className="text-blue-600 hover:underline">
                basementhustlellc@gmail.com
              </a>
              <br />
              <strong>Website:</strong>{' '}
              <a href="https://voicelite.app" className="text-blue-600 hover:underline">
                https://voicelite.app
              </a>
            </p>
          </section>

          <div className="mt-12 pt-6 border-t border-gray-200">
            <p className="text-sm text-gray-500">
              By using VoiceLite, you acknowledge that you have read and understood this Privacy Policy.
            </p>
          </div>
        </div>

        <div className="mt-8 pt-6 border-t border-gray-200">
          <a href="/" className="text-blue-600 hover:underline">
            ← Back to Home
          </a>
        </div>
      </div>
    </div>
  );
}
