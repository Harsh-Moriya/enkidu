import { Refusal, send, upload } from './api';
import { compose } from './files';

const pictureTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'];
// What one message may carry, and how large each picture may be.
const mostPictures = 8;
const mostPictureBytes = 5 * 1024 * 1024;

async function shrink(picture: File): Promise<Blob> {
  const drawn = await createImageBitmap(picture);
  const scale = Math.min(1, 2048 / Math.max(drawn.width, drawn.height));
  const canvas = new OffscreenCanvas(Math.round(drawn.width * scale), Math.round(drawn.height * scale));
  canvas.getContext('2d')!.drawImage(drawn, 0, 0, canvas.width, canvas.height);
  return canvas.convertToBlob({ type: 'image/jpeg', quality: 0.85 });
}

async function asImage(picture: File): Promise<{ mediaType: string; data: string }> {
  const blob = picture.size > mostPictureBytes ? await shrink(picture) : picture;
  const url = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result as string);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
  return { mediaType: blob.type, data: url.slice(url.indexOf(',') + 1) };
}

/** Sends a message with what was attached: pictures go with it, and other files are kept in the chat's folder first. */
export async function sendWith(id: string, text: string, files: File[]): Promise<void> {
  const pictures = files.filter(file => pictureTypes.includes(file.type)).slice(0, mostPictures);
  const notes: string[] = [];
  for (const file of files.filter(file => !pictures.includes(file))) {
    notes.push(await upload(id, file));
  }

  if (pictures.length > 0) {
    try {
      await send(id, compose(text, notes), await Promise.all(pictures.map(asImage)));
      return;
    } catch (failure) {
      if (!(failure instanceof Refusal)) {
        throw failure;
      }
    }

    // A model that cannot be sent pictures is told of them as files.
    for (const file of pictures) {
      notes.push(await upload(id, file));
    }
  }

  await send(id, compose(text, notes));
}
