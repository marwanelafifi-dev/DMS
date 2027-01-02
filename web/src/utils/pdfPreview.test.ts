import { Blob as NativeBlob } from 'node:buffer';
import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import { pdfPreviewBlob } from './pdfPreview';

describe('PDF preview', () => {
  beforeAll(() => vi.stubGlobal('Blob', NativeBlob));
  afterAll(() => vi.unstubAllGlobals());
  it('preserves the bytes and sets a fixed media type for a PDF header', async () => {
    const source = new Blob(['%PDF-1.7\n'], { type: 'text/plain' });
    const pdf = await pdfPreviewBlob(source);
    expect(pdf.type).toBe('application/pdf');
    expect(await pdf.text()).toBe(await source.text());
  });

  it('rejects ordinary text even when labelled as a PDF', async () => {
    await expect(pdfPreviewBlob(new Blob(['Meeting notes'], { type: 'application/pdf' }))).rejects.toThrow('PDF header');
  });
});
