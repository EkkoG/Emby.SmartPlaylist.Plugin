export function convertObjectPropValues(obj: any, converter: (o: any) => any) {
    if (!obj || typeof obj !== 'object') {
        return;
    }

    Object.keys(obj).forEach(key => {
        obj[key] = converter(obj[key]);

        if (obj[key] !== null && typeof obj[key] === 'object' && !(obj[key] instanceof Date)) {
            convertObjectPropValues(obj[key], converter);
        }
    });
}
