using UnityEngine;
using UnityEngine.UI;

public class UI_Manager : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private NetworkManager networkManager;

    [Header("UI Elements")]
    [SerializeField] private InputField ipInputField;
    [SerializeField] private Button connectButton;
    [SerializeField] private Text statusText;

    private bool isConnecting;

    private void Awake()
    {
        if (networkManager == null)
            networkManager = FindObjectOfType<NetworkManager>();

        if (connectButton != null)
            connectButton.onClick.AddListener(OnConnectClicked);

        if (networkManager != null)
            networkManager.StatusChanged += OnStatusChanged;
    }

    private async void OnConnectClicked()
    {
        if (isConnecting)
            return;

        if (networkManager == null || ipInputField == null)
        {
            Debug.LogError("[UI] Missing NetworkManager or InputField!");
            return;
        }

        isConnecting = true;

        if (connectButton != null)
            connectButton.interactable = false;

        string address = ipInputField.text.Trim();

        bool connected = await networkManager.ConnectAsync(address);

        isConnecting = false;

        // Po udanym połączeniu blokujemy przycisk.
        // Po nieudanej próbie pozwalamy spróbować ponownie.
        if (connectButton != null)
            connectButton.interactable = !connected;
    }

    private void OnStatusChanged(string status)
    {
        if (statusText != null)
            statusText.text = status;

        // Po rozłączeniu można ponownie nacisnąć Connect.
        if (!isConnecting && connectButton != null)
            connectButton.interactable =
                status != "Połączono (TCP + UDP)";
    }

    private void OnDestroy()
    {
        if (connectButton != null)
            connectButton.onClick.RemoveListener(OnConnectClicked);

        if (networkManager != null)
            networkManager.StatusChanged -= OnStatusChanged;
    }
}