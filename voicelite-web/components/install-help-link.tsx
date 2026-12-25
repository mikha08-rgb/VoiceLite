'use client';

import { useEffect } from 'react';

const openAnswer = () => {
  const el = document.getElementById('install');
  if (el instanceof HTMLDetailsElement) el.open = true;
};

/** Browsers scroll to a closed <details> but leave it closed, so open it here, also when arriving at /#install. */
export function InstallHelpLink() {
  useEffect(() => {
    const check = () => { if (location.hash === '#install') openAnswer(); };
    check();
    addEventListener('hashchange', check);
    return () => removeEventListener('hashchange', check);
  }, []);

  return <a href="#install" onClick={openAnswer}>Windows may warn you about the installer. Here&apos;s what to do.</a>;
}
