/** Normalize preview data before giving it to the PDF renderer. */
export async function pdfPreviewBlob(blob: Blob): Promise<Blob> {
  if (await blob.slice(0, 5).text() !== '%PDF-') {
    throw new Error('This file does not contain a PDF header.');
  }
  return blob.slice(0, blob.size, 'application/pdf');
}
