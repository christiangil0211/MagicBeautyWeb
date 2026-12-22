// Temporal: URL por defecto del App Service hasta tener el dominio propio de la API.
export const environment = {
  production: true,
  apiBaseUrl: 'https://api-magic-beauty-g6fpcwbzaghbgjcu.centralus-01.azurewebsites.net/api',
  /**
   * Google Maps JavaScript API para el mapa con el pin de la tienda. La clave es
   * pública por diseño (viaja al navegador): se protege en Google Cloud
   * restringiéndola a los dominios del sitio y a la Maps JavaScript API. El mapId
   * se crea en Google Cloud › Google Maps Platform › Administración de mapas
   * (tipo JavaScript, vectorial); lo exigen los marcadores con imagen propia.
   * Vacíos: se muestra el mapa embebido de Google (sin pin propio).
   */
  googleMaps: {
    apiKey: 'AIzaSyAQ5qfMU8b5F1wa6LVaKMRHveF1AfSgwcs',
    mapId: '2a9a57cc745fc0043cde6fff'
  }
};
