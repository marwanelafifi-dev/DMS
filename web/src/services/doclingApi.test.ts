import { setSessionToken, clearSessionToken } from '../utils/api';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { doclingApi } from './doclingApi';

describe('same-origin Docling API client', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    clearSessionToken();
  });

  it('converts a stored source for preview without indexing it again', async () => {
    setSessionToken('test-session');
    const convertedDocument = {
      filename: 'operations review.pptx',
      content: '# Operations review',
    };
    const fetchMock = vi.fn().mockResolvedValue(
      new Response(JSON.stringify(convertedDocument), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const file = new File(['stored-content'], convertedDocument.filename, {
      type: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
    });
    const controller = new AbortController();

    await expect(doclingApi.convertDocument(file, controller.signal)).resolves.toEqual(convertedDocument);

    const [url, options] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe('/api/ocr/convert');
    expect(options.method).toBe('POST');
    expect(options.headers).toEqual({ Authorization: 'Bearer test-session' });
    expect((options.body as FormData).get('file')).toBe(file);
    expect(options.signal).toBe(controller.signal);
  });

  it('searches parsed document content with an encoded query', async () => {
    const matches = [
      {
        id: 4,
        filename: 'calibration.docx',
        content: 'Torque verification evidence',
        created_at: '2026-07-26 12:00:00',
      },
    ];
    const fetchMock = vi.fn().mockResolvedValue(
      new Response(JSON.stringify(matches), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
    );
    vi.stubGlobal('fetch', fetchMock);

    await expect(doclingApi.searchDocuments('torque & evidence')).resolves.toEqual(matches);

    expect(fetchMock).toHaveBeenCalledWith(
      '/api/ocr/search?q=torque+%26+evidence',
      expect.objectContaining({ signal: undefined }),
    );
  });
});
