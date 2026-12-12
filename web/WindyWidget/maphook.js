(function(){try{
  // Yalnızca Windy'nin kendi tıklama açılır penceresini/seçicisini gizler; harita serbestçe kaydırılır ve yakınlaştırılır.
  if(!document.getElementById('wp-nopop')){var st=document.createElement('style');st.id='wp-nopop';
    st.textContent='#picker,.picker,#mobile-ovr-select,.leaflet-popup,.leaflet-popup-pane .leaflet-popup,.mobile-picker,#detail,.detail-box,#embed-detail,#plugin-detail,.detail.plugin-desktop-bottom,.detail.plugin-mobile-bottom-red,[data-plugin="detail-rplanner"],[data-plugin="detail-rhpane"]{display:none!important;visibility:hidden!important}';
    (document.head||document.documentElement).appendChild(st);}
  return 1;
}catch(x){return 0;}})()
