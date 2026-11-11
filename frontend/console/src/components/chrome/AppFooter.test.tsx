/**
 * File: AppFooter.test.tsx
 * Proves the application footer and its config source: version, build, environment and Docs link come
 * from the supplied build env with neutral fallbacks (Docs falls back to the in-app /help guide), and the status indicator is an honest placeholder.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { AppFooter } from './AppFooter';
import { readAppInfo } from './appInfo';

describe('readAppInfo', () => {
  it('uses configured values, trimmed', () => {
    const info = readAppInfo({ VITE_ENVIRONMENT_NAME: ' Staging ', VITE_APP_VERSION: '1.4.0', VITE_APP_BUILD: 'abc123', VITE_DOCS_URL: 'https://d.test' });
    expect(info).toMatchObject({ environment: 'Staging', version: '1.4.0', build: 'abc123', docsUrl: 'https://d.test', docsIsExternal: true, isProduction: false });
  });

  it('falls back to neutral values, never inventing a version, and docs default to the in-app guide', () => {
    const info = readAppInfo({ MODE: 'development' });
    expect(info).toMatchObject({ environment: 'Development', version: 'unversioned', build: null, docsUrl: '/help', docsIsExternal: false });
    expect(readAppInfo({}).environment).toBe('Local');
  });
});

describe('AppFooter', () => {
  it('shows product, version, build, environment, status placeholder and the Docs link', () => {
    render(
      <MemoryRouter>
        <AppFooter info={readAppInfo({ VITE_ENVIRONMENT_NAME: 'Dev', VITE_APP_VERSION: '2.0.1', VITE_APP_BUILD: 'b42', VITE_DOCS_URL: 'https://d.test' })} />
      </MemoryRouter>,
    );
    const footer = screen.getByRole('contentinfo');
    expect(footer).toHaveTextContent('Agent Orchestration');
    expect(footer).toHaveTextContent('v2.0.1');
    expect(footer).toHaveTextContent('(b42)');
    expect(footer).toHaveTextContent('Dev');
    expect(footer).toHaveTextContent('All systems');
    expect(footer).toHaveTextContent('status not connected yet');
    expect(screen.getByRole('link', { name: 'Docs' })).toHaveAttribute('href', 'https://d.test');
  });

  it('points Docs at the in-app guide when no URL is configured', () => {
    render(
      <MemoryRouter>
        <AppFooter info={readAppInfo({})} />
      </MemoryRouter>,
    );
    const docs = screen.getByRole('link', { name: 'Docs' });
    expect(docs).toHaveAttribute('href', '/help');
    expect(docs).not.toHaveAttribute('target');
  });
});
