const MAX_SOURCE_BYTES = 10 * 1024 * 1024;
const MAX_OUTPUT_BYTES = 5 * 1024 * 1024;
const MAX_DIMENSION = 512;
const JPEG_SIGNATURE = [0xff, 0xd8, 0xff];
const PNG_SIGNATURE = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

export async function optimizeEmployeePhoto(file: File): Promise<File> {
  if (file.size === 0 || file.size > MAX_SOURCE_BYTES) {
    throw new Error('La foto no debe superar 10 MB.');
  }

  const header = new Uint8Array(await file.slice(0, 8).arrayBuffer());
  const isPng = PNG_SIGNATURE.every((byte, index) => header[index] === byte);
  const isJpeg = JPEG_SIGNATURE.every((byte, index) => header[index] === byte);
  const extension = file.name.split('.').pop()?.toLowerCase();
  const matchesExtension = isPng ? extension === 'png' : isJpeg ? ['jpg', 'jpeg'].includes(extension ?? '') : false;

  if (!matchesExtension || (file.type && file.type !== (isPng ? 'image/png' : 'image/jpeg'))) {
    throw new Error('La foto debe ser un archivo PNG o JPG/JPEG válido.');
  }

  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    throw new Error('No se pudo leer la imagen seleccionada.');
  }

  try {
    if (bitmap.width * bitmap.height > 40_000_000) {
      throw new Error('La imagen tiene demasiados píxeles para procesarla.');
    }

    const scale = Math.min(1, MAX_DIMENSION / Math.max(bitmap.width, bitmap.height));
    const width = Math.max(1, Math.round(bitmap.width * scale));
    const height = Math.max(1, Math.round(bitmap.height * scale));
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d');
    if (!context) throw new Error('No se pudo optimizar la imagen.');
    context.drawImage(bitmap, 0, 0, width, height);

    const type = isPng ? 'image/png' : 'image/jpeg';
    let blob = await canvasToBlob(canvas, type, 0.82);
    if (!isPng && blob.size > MAX_OUTPUT_BYTES) {
      blob = await canvasToBlob(canvas, type, 0.68);
    }
    if (blob.size > MAX_OUTPUT_BYTES) {
      throw new Error('La imagen optimizada supera el límite de 5 MB.');
    }

    const name = file.name.replace(/\.[^.]+$/, '') + (isPng ? '.png' : '.jpg');
    return new File([blob], name, { type, lastModified: Date.now() });
  } finally {
    bitmap.close();
  }
}

function canvasToBlob(canvas: HTMLCanvasElement, type: string, quality: number): Promise<Blob> {
  return new Promise((resolve, reject) => {
    canvas.toBlob(blob => blob ? resolve(blob) : reject(new Error('No se pudo codificar la imagen.')), type, quality);
  });
}
